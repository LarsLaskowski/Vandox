using Vandox.Backend.Hosting;
using Vandox.Storage;

namespace Vandox.Backend.Cli;

#pragma warning disable RH2003 // Skeleton: removed with the implementation
/// <summary>
/// <c>vandoxd compact</c>: rewrites the database in incremental vacuum mode. The service must be stopped.
/// </summary>
internal static class CompactCommand
{
    #region Methods

    /// <summary>
    /// Runs the sub-command.
    /// </summary>
    /// <param name="configPath">The path of the configuration file</param>
    /// <param name="environment">The environment as name and value pairs</param>
    /// <param name="stdout">Standard output: the sizes</param>
    /// <param name="stderr">Standard error: the log</param>
    /// <param name="hooks">The hooks of the host</param>
    /// <param name="cancellationToken">The cancellation token</param>
    /// <returns>The exit code: 0 when the database is compacted or already incremental, 1 otherwise</returns>
    internal static Task<int> RunAsync(string configPath, IEnumerable<KeyValuePair<string, string>> environment, TextWriter stdout, TextWriter stderr, ServeHooks hooks, CancellationToken cancellationToken)
    {
        throw new NotImplementedException();
    }

    /// <summary>
    /// Formats the summary that goes to standard output.
    /// </summary>
    /// <param name="result">The result of the compaction</param>
    /// <returns>The text</returns>
    internal static string FormatSummary(CompactResult result)
    {
        throw new NotImplementedException();
    }

    #endregion // Methods
}
#pragma warning restore RH2003 // Skeleton: removed with the implementation