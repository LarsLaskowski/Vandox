using System.Globalization;

using Microsoft.Extensions.Logging;

using Vandox.Backend.Hosting;
using Vandox.Core.Incidents;
using Vandox.Core.Model;
using Vandox.Core.Signatures;
using Vandox.Storage;

namespace Vandox.Backend.Incidents;

/// <summary>
/// Rebuilds the incidents from everything stored: finds the OOM kills, builds the incident of each cluster and saves it.
/// </summary>
public sealed class IncidentReconstructor
{
    #region Constants

    /// <summary>
    /// The page size of log line reads.
    /// </summary>
    internal const int LinePage = 1000;

    /// <summary>
    /// The page size of metric reads.
    /// </summary>
    internal const int MetricPage = 1000;

    /// <summary>
    /// The page size of process and connection snapshot reads.
    /// </summary>
    internal const int SnapshotPage = 1;

    #endregion // Constants

    #region Fields

    private static readonly TimeSpan _gapBefore = TimeSpan.FromHours(1);
    private static readonly TimeSpan _gapAfter = TimeSpan.FromDays(7);

    private readonly IRecordReader _records;
    private readonly ILogTemplateReader _templates;
    private readonly IIncidentStore _incidents;
    private readonly SignatureCatalog _catalog;
    private readonly TimeSpan _before;
    private readonly TimeSpan _after;
    private readonly TimeProvider _clock;

    #endregion // Fields

    #region Properties

    /// <summary>
    /// Gets the logger that reports skipped incidents; <c>null</c> for none.
    /// </summary>
    public ILogger? Logger { get; init; }

    /// <summary>
    /// Gets the start of the log period; a kill cluster whose window starts before it is rebuilt only when a hold or an import keeps it; <c>null</c> for no limit.
    /// </summary>
    public DateTimeOffset? LogPeriodStart { get; init; }

    /// <summary>
    /// Gets the store that holds the retention holds; <c>null</c> for none.
    /// </summary>
    public IRetentionStore? Holds { get; init; }

    #endregion // Properties

    #region Constructors

    /// <summary>
    /// Initializes a new instance of the <see cref="IncidentReconstructor"/> class.
    /// </summary>
    /// <param name="records">The reader of stored records</param>
    /// <param name="templates">The reader of log templates</param>
    /// <param name="incidents">The incident store</param>
    /// <param name="catalog">The signature catalog</param>
    /// <param name="before">The window before a kill</param>
    /// <param name="after">The window after a kill</param>
    /// <param name="clock">The clock that stamps the saved incidents</param>
    public IncidentReconstructor(IRecordReader records, ILogTemplateReader templates, IIncidentStore incidents, SignatureCatalog catalog, TimeSpan before, TimeSpan after, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(records);
        ArgumentNullException.ThrowIfNull(templates);
        ArgumentNullException.ThrowIfNull(incidents);
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(clock);

        _records = records;
        _templates = templates;
        _incidents = incidents;
        _catalog = catalog;
        _before = before;
        _after = after;
        _clock = clock;
    }

    #endregion // Constructors

    #region Methods

    /// <summary>
    /// Rebuilds the incidents of a range that overlap one of its touches.
    /// </summary>
    /// <param name="range">The range and its touches</param>
    /// <param name="saved">Called with every incident that was saved, in time order</param>
    /// <param name="cancellationToken">The cancellation token</param>
    /// <returns>The counts; <see cref="ReconstructionResult.Kept"/> stays 0</returns>
    /// <exception cref="StoreException">The store failed, or a page of records did not advance</exception>
    /// <exception cref="OperationCanceledException">The run was cancelled</exception>
    public async Task<ReconstructionResult> RebuildAsync(ReconstructionRange range, Func<SavedIncident, Task> saved, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(range);
        ArgumentNullException.ThrowIfNull(saved);

        return await ScanAsync(range.Start, range.End, range.Touches, saved, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Rebuilds the incidents.
    /// </summary>
    /// <param name="saved">Called with every incident that was saved, in time order</param>
    /// <param name="cancellationToken">The cancellation token</param>
    /// <returns>The counts</returns>
    /// <exception cref="StoreException">The store failed, or a page of records did not advance</exception>
    /// <exception cref="OperationCanceledException">The run was cancelled</exception>
    public async Task<ReconstructionResult> RunAsync(Func<SavedIncident, Task> saved, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(saved);

        var result = await ScanAsync(StorableTime.Min, StorableTime.Max, null, saved, cancellationToken).ConfigureAwait(false);
        var stored = await _incidents.CountIncidentsAsync(cancellationToken).ConfigureAwait(false);

        result.Kept = Math.Max(0, stored - (result.Created + result.Updated + result.Unchanged));

        return result;
    }

    /// <summary>
    /// Creates the range query of a kind over the window of a cluster.
    /// </summary>
    /// <param name="kind">The record kind</param>
    /// <param name="cluster">The cluster</param>
    /// <returns>The query without paging fields</returns>
    private static RecordQuery Window(string kind, KillCluster cluster)
    {
        return new RecordQuery
               {
                   Kind = kind,
                   From = cluster.Start,
                   To = cluster.End
               };
    }

    /// <summary>
    /// Tells whether the window of a cluster overlaps one of the touches; without touches every cluster counts.
    /// </summary>
    /// <param name="cluster">The cluster</param>
    /// <param name="touches">The touches, or <c>null</c></param>
    /// <returns><c>true</c> when the cluster is to be built</returns>
    private static bool Touched(KillCluster cluster, IReadOnlyList<IncidentTouch>? touches)
    {
        return touches is null || touches.Any(touch => touch.Start < cluster.End && touch.End > cluster.Start);
    }

    /// <summary>
    /// Creates the queries of several kinds over one range.
    /// </summary>
    /// <param name="start">The start</param>
    /// <param name="end">The end, exclusive</param>
    /// <param name="kinds">The record kinds</param>
    /// <returns>The queries without paging fields</returns>
    private static List<RecordQuery> Ranges(DateTimeOffset start, DateTimeOffset end, params string[] kinds)
    {
        return [
                   .. kinds.Select(kind => new RecordQuery
                                           {
                                               Kind = kind,
                                               From = start,
                                               To = end
                                           })
               ];
    }

    /// <summary>
    /// Counts the outcome of a save.
    /// </summary>
    /// <param name="result">The counts</param>
    /// <param name="outcome">The save result</param>
    private static void Count(ReconstructionResult result, IncidentSaveResult outcome)
    {
        result.Merged += outcome.Merged;

        switch (outcome.Outcome)
        {
            case IncidentSaveOutcome.Created:
                result.Created++;

                break;

            case IncidentSaveOutcome.Updated:
                result.Updated++;

                break;

            default:
                result.Unchanged++;

                break;
        }
    }

    /// <summary>
    /// Finds the kills of a range of capture times in the log lines and the kernel events, and builds the incident of each cluster
    /// that overlaps a touch (every cluster without touches).
    /// </summary>
    /// <param name="start">The start of the range</param>
    /// <param name="end">The end of the range, exclusive</param>
    /// <param name="touches">The touches, or <c>null</c> for none to check</param>
    /// <param name="saved">Called with every incident that was saved</param>
    /// <param name="cancellationToken">The cancellation token</param>
    /// <returns>The counts</returns>
    private async Task<ReconstructionResult> ScanAsync(DateTimeOffset start, DateTimeOffset end, IReadOnlyList<IncidentTouch>? touches, Func<SavedIncident, Task> saved, CancellationToken cancellationToken)
    {
        var result = new ReconstructionResult();
        var clusterer = new KillClusterer(_before, _after);
        var detector = new SignatureDetector(_catalog);
        var closed = new List<DetectedEvent>();
        var openHasAgentKill = false;
        var openHasLiveKill = false;

        async Task OnClusterAsync(KillCluster? cluster, bool hasAgentKill, bool hasLiveKill)
        {
            if (cluster is not null && Touched(cluster, touches))
            {
                await ProcessAsync(cluster, hasAgentKill, hasLiveKill, saved, result, cancellationToken).ConfigureAwait(false);
            }
        }

        async Task DrainAsync()
        {
            foreach (var detected in closed.Where(item => item.SignatureId == IncidentSignatures.OomKill))
            {
                var cluster = clusterer.Add(detected);
                var closedHasAgentKill = openHasAgentKill;
                var closedHasLiveKill = openHasLiveKill;

                result.Kills++;
                openHasAgentKill = cluster is null ? openHasAgentKill || detected.HasAgentRecord : detected.HasAgentRecord;
                openHasLiveKill = cluster is null ? openHasLiveKill || detected.HasLiveRecord : detected.HasLiveRecord;
                await OnClusterAsync(cluster, closedHasAgentKill, closedHasLiveKill).ConfigureAwait(false);
            }

            closed.Clear();
        }

        await RecordPager.PageMergedAsync(_records,
                                          Ranges(start, end, RecordKind.LogLine, RecordKind.KernelEvent),
                                          LinePage,
                                          async record =>
                                          {
                                              if (record.Record.Data is LogLine)
                                              {
                                                  result.LinesRead++;
                                              }

                                              detector.Add(record.Id, record.Record, record.Live, closed);
                                              await DrainAsync().ConfigureAwait(false);
                                          },
                                          cancellationToken)
                         .ConfigureAwait(false);
        detector.Complete(closed);
        await DrainAsync().ConfigureAwait(false);
        await OnClusterAsync(clusterer.Complete(), openHasAgentKill, openHasLiveKill).ConfigureAwait(false);

        return result;
    }

    /// <summary>
    /// Builds and saves the incident of a cluster.
    /// </summary>
    /// <param name="cluster">The cluster</param>
    /// <param name="hasAgentKill">Whether a kill of the cluster does not come from an imported record</param>
    /// <param name="hasLiveKill">Whether a record of a kill of the cluster was stored live</param>
    /// <param name="saved">Called with the saved incident</param>
    /// <param name="result">The counts</param>
    /// <param name="cancellationToken">The cancellation token</param>
    /// <returns>A task that completes when the incident is saved or skipped</returns>
    private async Task ProcessAsync(KillCluster cluster, bool hasAgentKill, bool hasLiveKill, Func<SavedIncident, Task> saved, ReconstructionResult result, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (await IsLeftUnchangedAsync(cluster, hasAgentKill, cancellationToken).ConfigureAwait(false))
        {
            result.Unchanged++;

            return;
        }

        var builder = new IncidentBuilder(cluster, _before, _after);

        await ReadWindowAsync(builder, cluster, cancellationToken).ConfigureAwait(false);
        await AddTemplatesAsync(builder, cluster, cancellationToken).ConfigureAwait(false);

        var incident = builder.Build();

        incident.DetectedLive = hasLiveKill;
        result.Incidents++;

        try
        {
            var outcome = await _incidents.SaveIncidentAsync(incident, _clock.GetUtcNow(), cancellationToken).ConfigureAwait(false);

            Count(result, outcome);
            await saved(new SavedIncident
                        {
                            Result = outcome,
                            Incident = incident
                        }).ConfigureAwait(false);
        }
        catch (InvalidIncidentException exception)
        {
            result.Skipped++;
            Logger?.IncidentSkipped(incident.FirstKillAt.ToString("O", CultureInfo.InvariantCulture), exception.Message);
        }
    }

    /// <summary>
    /// Determines whether a cluster is left as it is: its window starts before the log period, where agent data is removed, and neither one
    /// hold keeps its whole window nor are all its kills imported. The stored incidents it overlaps stay unchanged.
    /// </summary>
    /// <param name="cluster">The cluster</param>
    /// <param name="hasAgentKill">Whether a kill of the cluster does not come from an imported record</param>
    /// <param name="cancellationToken">The cancellation token</param>
    /// <returns>A task that returns <c>true</c> when the cluster is not built</returns>
    private async Task<bool> IsLeftUnchangedAsync(KillCluster cluster, bool hasAgentKill, CancellationToken cancellationToken)
    {
        if (LogPeriodStart is not { } start || cluster.Start >= start || hasAgentKill == false)
        {
            return false;
        }

        if (Holds is null)
        {
            return true;
        }

        var holds = await Holds.HoldsAsync(cluster.Start, cluster.End, cancellationToken).ConfigureAwait(false);

        return holds.Any(hold => hold.Start <= cluster.Start && hold.End >= cluster.End) == false;
    }

    /// <summary>
    /// Reads the events of the log lines and the kernel events of the window, then the gaps that overlap it, into the builder.
    /// </summary>
    /// <param name="builder">The builder</param>
    /// <param name="cluster">The cluster whose window is read</param>
    /// <param name="cancellationToken">The cancellation token</param>
    /// <returns>A task that completes when the events and the gaps are read</returns>
    private async Task ReadEventsAsync(IncidentBuilder builder, KillCluster cluster, CancellationToken cancellationToken)
    {
        var detector = new SignatureDetector(_catalog);
        var closed = new List<DetectedEvent>();

        await RecordPager.PageMergedAsync(_records,
                                          Ranges(cluster.Start, cluster.End, RecordKind.LogLine, RecordKind.KernelEvent),
                                          LinePage,
                                          record =>
                                          {
                                              detector.Add(record.Id, record.Record, record.Live, closed);
                                              closed.ForEach(builder.AddEvent);
                                              closed.Clear();

                                              return Task.CompletedTask;
                                          },
                                          cancellationToken)
                         .ConfigureAwait(false);
        detector.Complete(closed);
        closed.ForEach(builder.AddEvent);

        await RecordPager.PageAsync(_records,
                                    new RecordQuery
                                    {
                                        Kind = RecordKind.Gap,
                                        From = StorableTime.Add(cluster.Start, -_gapBefore),
                                        To = StorableTime.Add(cluster.End, _gapAfter)
                                    },
                                    LinePage,
                                    record =>
                                    {
                                        if (record.Record.Data is Gap gap && gap.From < cluster.End && gap.To > cluster.Start)
                                        {
                                            builder.AddGap(record.Id, gap);
                                        }

                                        return Task.CompletedTask;
                                    },
                                    cancellationToken)
                         .ConfigureAwait(false);
    }

    /// <summary>
    /// Reads the log lines, the process and connection snapshots and the metrics of the window into the builder. The lines
    /// come first because the builder judges the snapshots by the last boot.
    /// </summary>
    /// <param name="builder">The builder</param>
    /// <param name="cluster">The cluster whose window is read</param>
    /// <param name="cancellationToken">The cancellation token</param>
    /// <returns>A task that completes when the window is read</returns>
    private async Task ReadWindowAsync(IncidentBuilder builder, KillCluster cluster, CancellationToken cancellationToken)
    {
        await ReadEventsAsync(builder, cluster, cancellationToken).ConfigureAwait(false);

        await RecordPager.PageAsync(_records,
                                    Window(RecordKind.ProcessSnapshot, cluster),
                                    SnapshotPage,
                                    record =>
                                    {
                                        if (record.Record.Data is ProcessSnapshot snapshot)
                                        {
                                            builder.AddProcessSnapshot(record.Id, record.Record.CapturedAt, snapshot);
                                        }

                                        return Task.CompletedTask;
                                    },
                                    cancellationToken)
                         .ConfigureAwait(false);
        await RecordPager.PageAsync(_records,
                                    Window(RecordKind.ConnectionSnapshot, cluster),
                                    SnapshotPage,
                                    record =>
                                    {
                                        if (record.Record.Data is ConnectionSnapshot snapshot)
                                        {
                                            builder.AddConnectionSnapshot(record.Id, record.Record.CapturedAt, snapshot);
                                        }

                                        return Task.CompletedTask;
                                    },
                                    cancellationToken)
                         .ConfigureAwait(false);
        await RecordPager.PageAsync(_records,
                                    Window(RecordKind.Metric, cluster),
                                    MetricPage,
                                    record =>
                                    {
                                        if (record.Record.Data is MetricPoint metric)
                                        {
                                            builder.AddMetric(record.Record.Source, record.Record.CapturedAt, metric);
                                        }

                                        return Task.CompletedTask;
                                    },
                                    cancellationToken)
                         .ConfigureAwait(false);
    }

    /// <summary>
    /// Reads the new templates and the template spikes of the window into the builder.
    /// </summary>
    /// <param name="builder">The builder</param>
    /// <param name="cluster">The cluster whose window is read</param>
    /// <param name="cancellationToken">The cancellation token</param>
    /// <returns>A task that completes when the templates are read</returns>
    private async Task AddTemplatesAsync(IncidentBuilder builder, KillCluster cluster, CancellationToken cancellationToken)
    {
        var created = await _templates.NewTemplatesAsync(new NewTemplateQuery
                                                         {
                                                             From = cluster.Start,
                                                             To = cluster.End,
                                                             Limit = IncidentLimits.MaxTemplates
                                                         },
                                                         cancellationToken)
                                      .ConfigureAwait(false);

        foreach (var template in created)
        {
            builder.AddNewTemplate(new IncidentNewTemplate
                                   {
                                       Source = template.Source,
                                       Program = template.Program,
                                       Template = template.Template,
                                       FirstSeen = template.FirstSeen,
                                       Count = template.Count
                                   });
        }

        var limit = cluster.Start.AddHours(StorageLimits.MaxSpikeRangeHours);
        var spikes = await _templates.TemplateSpikesAsync(new TemplateSpikeQuery
                                                          {
                                                              From = cluster.Start,
                                                              To = cluster.End < limit ? cluster.End : limit,
                                                              Limit = IncidentLimits.MaxTemplates
                                                          },
                                                          cancellationToken)
                                     .ConfigureAwait(false);

        foreach (var spike in spikes)
        {
            builder.AddTemplateSpike(new IncidentTemplateSpike
                                     {
                                         Source = spike.Template.Source,
                                         Program = spike.Template.Program,
                                         Template = spike.Template.Template,
                                         Hour = spike.Hour,
                                         Count = spike.Count,
                                         UsualLevel = spike.UsualLevel
                                     });
        }
    }

    #endregion // Methods
}