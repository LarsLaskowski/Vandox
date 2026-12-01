using System.Diagnostics.CodeAnalysis;

namespace Vandox.StorageBenchmark;

/// <summary>
/// Measures the write path alone and while a backup copy runs (<c>docs/BENCHMARKS.md</c>, <i>Backup</i>).
/// </summary>
[ExcludeFromCodeCoverage]
internal static class BackupBenchmark
{
    #region Methods

    // Skeleton: removed with the implementation
#pragma warning disable RH2003
    /// <summary>
    /// Runs the measurement in a database in a new folder below a directory and prints the times.
    /// </summary>
    /// <param name="directory">The existing directory on the volume to measure</param>
    /// <param name="size">The number of records of one batch</param>
    /// <param name="cancellationToken">Cancels the measurement</param>
    /// <returns>A task that completes when the times are printed</returns>
    internal static Task RunAsync(string directory, int size, CancellationToken cancellationToken)
    {
        throw new NotImplementedException();
    }

#pragma warning restore RH2003

    #endregion // Methods
}