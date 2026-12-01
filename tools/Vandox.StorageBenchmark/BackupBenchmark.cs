using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.InteropServices;

using Vandox.Core.Model;
using Vandox.Storage;

namespace Vandox.StorageBenchmark;

/// <summary>
/// Measures the write path alone and while a backup copy runs (<c>docs/BENCHMARKS.md</c>, <i>Backup</i>): a store of about 1 GiB is
/// built in a new folder, then the median of five batches is timed with no copy and while <see cref="SqliteStore.CopyToAsync"/> copies
/// it into a new file beside the database: batches run until at least one copy has finished both stages (<c>VACUUM INTO</c> with its
/// check, then the byte copy) and at least five batches are done, and each batch is assigned to the stage it ran in.
/// </summary>
[ExcludeFromCodeCoverage]
internal static class BackupBenchmark
{
    #region Constants

    /// <summary>
    /// The option that selects this measurement.
    /// </summary>
    internal const string Option = "--backup";

    private const int Batches = 5;
    private const long TargetBytes = 1024L * 1024 * 1024;
    private const int FillSize = 10000;
    private const int PollMilliseconds = 20;
    private const double CriterionMilliseconds = 1000;
    private const string AgentId = "benchmark";
    private const string BootId = "0123abcd-0123-0123-0123-0123456789ab";

    private const int StageVacuum = 0;
    private const int StageBytes = 1;
    private const int StageNone = 2;

    #endregion // Constants

    #region Fields

    private static int _stage = StageNone;

    private static int _completedCopies;

    #endregion // Fields

    #region Methods

    /// <summary>
    /// Runs the measurement in a database in a new folder below a directory and prints the times.
    /// </summary>
    /// <param name="directory">The existing directory on the volume to measure</param>
    /// <param name="size">The number of records of one batch</param>
    /// <param name="cancellationToken">Cancels the measurement</param>
    /// <returns>A task that completes when the times are printed</returns>
    internal static async Task RunAsync(string directory, int size, CancellationToken cancellationToken)
    {
        var work = Path.Combine(directory, $"vandox-storage-benchmark-{Guid.NewGuid():N}");

        Directory.CreateDirectory(work);

        try
        {
            Console.WriteLine($"{RuntimeInformation.OSDescription}; {RuntimeInformation.FrameworkDescription}; {Environment.ProcessorCount} logical CPUs");
            Console.WriteLine($"database below {directory}; a store of about 1 GiB, then {Batches} batches of {size} metric points alone and while a backup copy runs");

            var store = await SqliteStore.OpenAsync(work, cancellationToken).ConfigureAwait(false);

            await using (store.ConfigureAwait(false))
            {
                var seq = await FillAsync(store, cancellationToken).ConfigureAwait(false);

                Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"store built: {store.GetDatabaseBytes() / (1024.0 * 1024 * 1024):F2} GiB"));

                var (alone, next) = await TimeBatchesAsync(store, size, seq, "alone", cancellationToken).ConfigureAwait(false);

                var during = await TimeBatchesDuringCopyAsync(store, work, size, next, cancellationToken).ConfigureAwait(false);

                Report(alone, during);
            }
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Directory.Delete(work, true);
        }
    }

    /// <summary>
    /// Prints the medians and the verdict.
    /// </summary>
    /// <param name="alone">The times of the batches without a copy in milliseconds</param>
    /// <param name="during">The times of the batches during a copy in milliseconds, and the stage of each: 0 for <c>VACUUM INTO</c> with its check, 1 for the byte copy, 2 for a batch that ran in more than one</param>
    private static void Report(List<double> alone, List<(double Time, int Stage)> during)
    {
        var medianAlone = Median(alone);
        var all = during.Select(batch => batch.Time).ToList();
        var medianDuring = Median(all);
        var vacuum = during.Where(batch => batch.Stage == StageVacuum).Select(batch => batch.Time).ToList();
        var bytes = during.Where(batch => batch.Stage == StageBytes).Select(batch => batch.Time).ToList();

        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"median of {alone.Count} batches alone: {medianAlone:F0} ms"));
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"median of {all.Count} batches during a copy: {medianDuring:F0} ms ({medianDuring / medianAlone:F2} times), slowest {all.Max():F0} ms"));
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  during VACUUM INTO and the check: median {Median(vacuum):F0} ms ({vacuum.Count} batches)"));
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  during the byte copy: median {Median(bytes):F0} ms ({bytes.Count} batches)"));
        Console.WriteLine(medianDuring < CriterionMilliseconds && Median(vacuum) < CriterionMilliseconds && (bytes.Count == 0 || Median(bytes) < CriterionMilliseconds) ? "write criterion during a copy (median of the batches under 1000 ms, each stage too): met" : "write criterion during a copy (median of the batches under 1000 ms, each stage too): NOT met");
    }

    /// <summary>
    /// Writes batches until the database file and its log reach the target size.
    /// </summary>
    /// <param name="store">The store</param>
    /// <param name="cancellationToken">Cancels the measurement</param>
    /// <returns>A task that returns the next sequence number</returns>
    private static async Task<ulong> FillAsync(SqliteStore store, CancellationToken cancellationToken)
    {
        var seq = 1UL;

        while (store.GetDatabaseBytes() < TargetBytes)
        {
            await store.WriteBatchAsync(Build(FillSize, ref seq), cancellationToken).ConfigureAwait(false);
        }

        return seq;
    }

    /// <summary>
    /// Times batches of metric points, one transaction each.
    /// </summary>
    /// <param name="store">The store</param>
    /// <param name="size">The number of records of one batch</param>
    /// <param name="seq">The first sequence number</param>
    /// <param name="label">What runs beside the batches, for the output</param>
    /// <param name="cancellationToken">Cancels the measurement</param>
    /// <returns>A task that returns the times in milliseconds and the next sequence number</returns>
    private static async Task<(List<double> Times, ulong Next)> TimeBatchesAsync(SqliteStore store, int size, ulong seq, string label, CancellationToken cancellationToken)
    {
        var times = new List<double>();

        for (var batch = 1; batch <= Batches; batch++)
        {
            var content = Build(size, ref seq);
            var watch = Stopwatch.StartNew();
            var result = await store.WriteBatchAsync(content, cancellationToken).ConfigureAwait(false);

            watch.Stop();
            times.Add(watch.Elapsed.TotalMilliseconds);
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"batch {batch} {label}: {watch.Elapsed.TotalMilliseconds:F0} ms, {result.Stored} records stored"));
        }

        return (times, seq);
    }

    /// <summary>
    /// Times batches while copies of the database run one after the other, until one copy has finished and at least five batches are done.
    /// </summary>
    /// <param name="store">The store</param>
    /// <param name="work">The folder of the database, which also receives the copies</param>
    /// <param name="size">The number of records of one batch</param>
    /// <param name="seq">The first sequence number</param>
    /// <param name="cancellationToken">Cancels the measurement</param>
    /// <returns>A task that returns the time of each batch in milliseconds with its stage</returns>
    private static async Task<List<(double Time, int Stage)>> TimeBatchesDuringCopyAsync(SqliteStore store, string work, int size, ulong seq, CancellationToken cancellationToken)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var times = new List<(double Time, int Stage)>();

        Volatile.Write(ref _completedCopies, 0);

        var copying = Task.Run(() => CopyRepeatedlyAsync(store, work, stop.Token), CancellationToken.None);

        try
        {
            while (times.Count < Batches || Volatile.Read(ref _completedCopies) == 0)
            {
                var content = Build(size, ref seq);
                var before = Volatile.Read(ref _stage);
                var watch = Stopwatch.StartNew();
                var result = await store.WriteBatchAsync(content, cancellationToken).ConfigureAwait(false);

                watch.Stop();

                var after = Volatile.Read(ref _stage);
                var stage = before == after ? before : StageNone;

                times.Add((watch.Elapsed.TotalMilliseconds, stage));
                Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"batch {times.Count} during a copy ({StageName(stage)}): {watch.Elapsed.TotalMilliseconds:F0} ms, {result.Stored} records stored"));
            }

            return times;
        }
        finally
        {
            await stop.CancelAsync().ConfigureAwait(false);

            await copying.ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Names a stage for the output.
    /// </summary>
    /// <param name="stage">The stage</param>
    /// <returns>The name</returns>
    private static string StageName(int stage)
    {
        return stage switch
               {
                   StageVacuum => "VACUUM INTO and check",
                   StageBytes => "byte copy",
                   _ => "no single stage"
               };
    }

    /// <summary>
    /// Copies the database into new files one after the other until the token is cancelled, and prints the seconds of each stage:
    /// <c>VACUUM INTO</c> with its check until the first bytes reach the copy, then the byte copy.
    /// </summary>
    /// <param name="store">The store</param>
    /// <param name="work">The folder of the database, which also receives the copies</param>
    /// <param name="cancellationToken">Stops the copies; the copy that runs is interrupted</param>
    /// <returns>A task that completes when the last copy ended</returns>
    private static async Task CopyRepeatedlyAsync(SqliteStore store, string work, CancellationToken cancellationToken)
    {
        var number = 0;

        while (cancellationToken.IsCancellationRequested == false)
        {
            number++;

            var path = Path.Combine(work, $"copy-{number.ToString(CultureInfo.InvariantCulture)}.db");
            var target = new FileStream(path,
                                        new FileStreamOptions
                                        {
                                            Mode = FileMode.CreateNew,
                                            Access = FileAccess.ReadWrite,
                                            Share = FileShare.None
                                        });

            try
            {
                await using (target.ConfigureAwait(false))
                {
                    await CopyOnceAsync(store, target, path, number, cancellationToken).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"copy {number}: interrupted when the batches ended"));
            }
            finally
            {
                File.Delete(path);
            }
        }
    }

    /// <summary>
    /// Runs one copy and prints the seconds of its two stages.
    /// </summary>
    /// <param name="store">The store</param>
    /// <param name="target">The file to copy into</param>
    /// <param name="path">The path of the file</param>
    /// <param name="number">The number of the copy</param>
    /// <param name="cancellationToken">Interrupts the copy</param>
    /// <returns>A task that completes when the copy is done</returns>
    private static async Task CopyOnceAsync(SqliteStore store, FileStream target, string path, int number, CancellationToken cancellationToken)
    {
        var watch = Stopwatch.StartNew();

        Volatile.Write(ref _stage, StageVacuum);

        var copy = store.CopyToAsync(target, cancellationToken);
        TimeSpan? firstBytes = null;

        while (copy.IsCompleted == false)
        {
            await Task.WhenAny(copy, Task.Delay(TimeSpan.FromMilliseconds(PollMilliseconds), CancellationToken.None)).ConfigureAwait(false);

            if (firstBytes is null && new FileInfo(path).Length > 0)
            {
                firstBytes = watch.Elapsed;
                Volatile.Write(ref _stage, StageBytes);
            }
        }

        var outcome = await copy.ConfigureAwait(false);

        Volatile.Write(ref _stage, StageNone);
        Interlocked.Increment(ref _completedCopies);

        var stage = firstBytes ?? watch.Elapsed;

        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"copy {number}: {outcome}, VACUUM INTO and check {stage.TotalSeconds:F1} s, byte copy {(watch.Elapsed - stage).TotalSeconds:F1} s, {new FileInfo(path).Length / (1024.0 * 1024):F0} MiB"));
    }

    /// <summary>
    /// Returns the median of the times.
    /// </summary>
    /// <param name="times">The times in milliseconds</param>
    /// <returns>The median, 0 for none</returns>
    private static double Median(List<double> times)
    {
        return times.Count == 0 ? 0 : times.Order().ElementAt(times.Count / 2);
    }

    /// <summary>
    /// Builds a batch of agent metric points.
    /// </summary>
    /// <param name="size">The number of records</param>
    /// <param name="seq">The next sequence number, advanced by <paramref name="size"/></param>
    /// <returns>The batch</returns>
    private static RecordBatch Build(int size, ref ulong seq)
    {
        var captured = new DateTimeOffset(2026, 10, 1, 10, 0, 0, TimeSpan.Zero);
        var records = new DataRecord[size];

        for (var index = 0; index < size; index++)
        {
            records[index] = new DataRecord
                             {
                                 Origin = RecordOrigin.Agent,
                                 Source = "host",
                                 Seq = seq++,
                                 CapturedAt = captured.AddSeconds(index % 3600),
                                 Data = new MetricPoint
                                        {
                                            Name = "cpu",
                                            Value = 1.5,
                                            Unit = "percent",
                                            Labels = new Dictionary<string, string>
                                                     {
                                                         ["cpu"] = "0",
                                                         ["a"] = "b"
                                                     }
                                        }
                             };
        }

        return new RecordBatch
               {
                   AgentId = AgentId,
                   BootId = BootId,
                   ClockOffsetNs = 0,
                   ReceivedAt = captured.AddMinutes(1),
                   Records = records
               };
    }

    #endregion // Methods
}