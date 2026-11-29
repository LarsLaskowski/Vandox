using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

using Vandox.Backend.Incidents;
using Vandox.Core.Model;
using Vandox.Core.Signatures;
using Vandox.Storage;

namespace Vandox.Backend.Tests;

/// <summary>
/// A real store in a temporary directory with the live incident pass over it, for the pass tests: agent records are written live or backfilled, as the agent's batches arrive.
/// </summary>
internal sealed class LiveRig : IAsyncDisposable
{
    #region Constants

    /// <summary>
    /// The window before a kill.
    /// </summary>
    internal static readonly TimeSpan Before = TimeSpan.FromHours(1);

    /// <summary>
    /// The window after a kill.
    /// </summary>
    internal static readonly TimeSpan After = TimeSpan.FromMinutes(30);

    /// <summary>
    /// The log period.
    /// </summary>
    internal static readonly TimeSpan LogPeriod = TimeSpan.FromDays(90);

    #endregion // Constants

    #region Fields

    private readonly TempDirectory _directory = new();

    private readonly CancellationToken _token;

    private readonly AgentRecords _agent = new();

    #endregion // Fields

    #region Constructors

    /// <summary>
    /// Initializes a new instance of the <see cref="LiveRig"/> class.
    /// </summary>
    /// <param name="now">The time of the clock</param>
    /// <param name="token">The token of the test</param>
    private LiveRig(DateTimeOffset now, CancellationToken token)
    {
        Clock = new FakeTimeProvider(now);
        _token = token;
        Store = null!;
        Incidents = null!;
        Pass = null!;
    }

    #endregion // Constructors

    #region Properties

    /// <summary>
    /// Gets the clock of the pass.
    /// </summary>
    internal FakeTimeProvider Clock { get; }

    /// <summary>
    /// Gets the logger of the pass and of its reconstructor.
    /// </summary>
    internal ListLogger Logger { get; } = new();

    /// <summary>
    /// Gets the real store.
    /// </summary>
    internal SqliteStore Store { get; private set; }

    /// <summary>
    /// Gets the incident store that the pass saves through.
    /// </summary>
    internal PassIncidentStore Incidents { get; private set; }

    /// <summary>
    /// Gets the pass over the store.
    /// </summary>
    internal LiveIncidentPass Pass { get; private set; }

    #endregion // Properties

    #region Methods

    /// <summary>
    /// Opens a store and creates the pass.
    /// </summary>
    /// <param name="now">The time of the clock</param>
    /// <param name="token">The token of the test</param>
    /// <returns>A task that returns the rig</returns>
    internal static async Task<LiveRig> CreateAsync(DateTimeOffset now, CancellationToken token)
    {
        var rig = new LiveRig(now, token);

        await rig.OpenAsync();

        return rig;
    }

    /// <summary>
    /// Creates a pass over a live store.
    /// </summary>
    /// <param name="live">The live store, or <c>null</c> for the real store</param>
    /// <returns>The pass</returns>
    internal LiveIncidentPass NewPass(ILiveIncidentStore? live = null)
    {
        return new LiveIncidentPass(live ?? Store, now => NewReconstructor(Incidents, now), Before, After, Clock, Logger);
    }

    /// <summary>
    /// Creates the reconstructor of a full run, over the real store.
    /// </summary>
    /// <returns>The reconstructor</returns>
    internal IncidentReconstructor NewReconstructor()
    {
        return NewReconstructor(Store, Clock.GetUtcNow());
    }

    /// <summary>
    /// Runs the pass once and checks that it was the start pass: the cursor is then the highest ID.
    /// </summary>
    /// <returns>A task that completes when the cursor is set</returns>
    internal async Task StartAsync()
    {
        var result = await Pass.RunAsync(_token);

        Assert.IsTrue(result.Started, "the first pass of a database starts the cursor");
    }

    /// <summary>
    /// Writes agent records one batch each, every one received when it was captured: live.
    /// </summary>
    /// <param name="records">The records</param>
    /// <returns>A task that completes when the records are stored</returns>
    internal async Task WriteLiveAsync(params DataRecord[] records)
    {
        foreach (var record in records)
        {
            await _agent.WriteAsync(Store, record.CapturedAt, _token, record);
        }
    }

    /// <summary>
    /// Writes agent records one batch each, every one received three hours after it was captured: backfilled.
    /// </summary>
    /// <param name="records">The records</param>
    /// <returns>A task that completes when the records are stored</returns>
    internal async Task WriteBackfilledAsync(params DataRecord[] records)
    {
        foreach (var record in records)
        {
            await _agent.WriteAsync(Store, record.CapturedAt.AddHours(3), _token, record);
        }
    }

    /// <summary>
    /// Writes agent records of one batch, received at a time.
    /// </summary>
    /// <param name="receivedAt">The time of the batch</param>
    /// <param name="records">The records</param>
    /// <returns>A task that completes when the records are stored</returns>
    internal Task WriteBatchAsync(DateTimeOffset receivedAt, params DataRecord[] records)
    {
        return _agent.WriteAsync(Store, receivedAt, _token, records);
    }

    /// <summary>
    /// Reads every stored incident, oldest window first.
    /// </summary>
    /// <returns>A task that returns the incidents</returns>
    internal async Task<IReadOnlyList<StoredIncident>> IncidentsAsync()
    {
        var all = await Store.IncidentsAsync(new IncidentQuery
                                             {
                                                 From = StorableTime.Min,
                                                 To = StorableTime.Max,
                                                 Limit = 1000
                                             },
                                             _token);

        return [.. all.OrderBy(stored => stored.Id)];
    }

    /// <summary>
    /// Closes the store and opens it again, as a restart of the service does.
    /// </summary>
    /// <returns>A task that completes when the store is open</returns>
    internal async Task ReopenAsync()
    {
        await Store.DisposeAsync();
        await OpenAsync();
    }

    /// <summary>
    /// Runs a statement on the database file through its own connection.
    /// </summary>
    /// <param name="sql">The statement</param>
    /// <returns>A task that completes when the statement ran</returns>
    internal async Task ExecuteAsync(string sql)
    {
        await using var connection = new SqliteConnection($"Data Source={Path.Combine(_directory.Path, StorageLimits.FileName)};Pooling=False");

        await connection.OpenAsync(_token);

        using var command = connection.CreateCommand();

#pragma warning disable CA2100 // the statement is a test-owned literal passed by the calling test
        command.CommandText = sql;
#pragma warning restore CA2100
        await command.ExecuteNonQueryAsync(_token);
    }

    /// <summary>
    /// Opens the store and creates the wrappers and the pass.
    /// </summary>
    /// <returns>A task that completes when the store is open</returns>
    private async Task OpenAsync()
    {
        Store = await SqliteStore.OpenAsync(_directory.Path, _token);
        Incidents = new PassIncidentStore(Store);
        Pass = NewPass();
    }

    /// <summary>
    /// Creates a reconstructor over the real store for a time.
    /// </summary>
    /// <param name="incidents">The store that saves the incidents</param>
    /// <param name="now">The time</param>
    /// <returns>The reconstructor</returns>
    private IncidentReconstructor NewReconstructor(IIncidentStore incidents, DateTimeOffset now)
    {
        return new IncidentReconstructor(Store, Store, incidents, BuiltInSignatures.Catalog, Before, After, Clock)
               {
                   Logger = Logger,
                   LogPeriodStart = now - LogPeriod,
                   Holds = Store
               };
    }

    #endregion // Methods

    #region IAsyncDisposable

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        await Store.DisposeAsync();

        _directory.Dispose();
    }

    #endregion // IAsyncDisposable
}