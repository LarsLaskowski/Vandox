using System.Globalization;

using Microsoft.Extensions.Logging;

using Vandox.Backend.Hosting;
using Vandox.Backend.Ingest;
using Vandox.Core.IO;
using Vandox.Storage;

namespace Vandox.Backend.Cli;

/// <summary>
/// <c>vandoxd compact</c>: rewrites the database in incremental vacuum mode. The service must be stopped.
/// </summary>
internal static class CompactCommand
{
    #region Constants

    private const string AlreadyIncrementalLine = "The database is already in incremental vacuum mode; nothing to do.\n";

    private const string BusyText = "the database is in use; stop the service first";

    private const string CheckFailedText = "the integrity check of the compacted copy failed; the database is unchanged";

    private const string WrongOwnerText = "vandox.db belongs to another user; run compact as the container's user";

    private const string WalNotEmptyText = "the write-ahead log could not be emptied; the database is unchanged";

    private const int LabelWidth = 21;

    #endregion // Constants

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
        return StoreCommand.RunConfiguredAsync(configPath, environment, stderr, hooks, (config, logger, _) => CompactAsync(config.Storage.Directory, hooks.FreeSpaceProbe ?? FreeSpace.Probe, logger, stdout, cancellationToken));
    }

    /// <summary>
    /// Formats the summary that goes to standard output.
    /// </summary>
    /// <param name="result">The result of the compaction</param>
    /// <returns>The text</returns>
    internal static string FormatSummary(CompactResult result)
    {
        if (result.Outcome == CompactOutcome.AlreadyIncremental)
        {
            return AlreadyIncrementalLine;
        }

        return string.Create(CultureInfo.InvariantCulture, $"{"Size before:",-LabelWidth}{result.BytesBefore} bytes\n{"Size after:",-LabelWidth}{result.BytesAfter} bytes\n");
    }

    /// <summary>
    /// Writes the summary of a compaction or logs why it did not happen.
    /// </summary>
    /// <param name="result">The result</param>
    /// <param name="logger">The logger</param>
    /// <param name="stdout">Standard output</param>
    /// <returns>The exit code</returns>
    internal static async Task<int> ReportAsync(CompactResult result, ILogger logger, TextWriter stdout)
    {
        switch (result.Outcome)
        {
            case CompactOutcome.Compacted:
            case CompactOutcome.AlreadyIncremental:
                {
                    await stdout.WriteAsync(FormatSummary(result)).ConfigureAwait(false);

                    return 0;
                }

            case CompactOutcome.NotEnoughSpace:
                {
                    logger.CompactNeedsSpace(result.BytesNeeded, result.BytesAvailable ?? -1);
                }
                break;

            case CompactOutcome.CheckFailed:
                {
                    logger.CompactFailed(CheckFailedText);
                }
                break;

            case CompactOutcome.WrongOwner:
                {
                    logger.CompactFailed(WrongOwnerText);
                }
                break;

            default:
                {
                    logger.CompactFailed(WalNotEmptyText);
                }
                break;
        }

        return 1;
    }

    /// <summary>
    /// Returns whether a file belongs to the user of the process.
    /// </summary>
    /// <param name="path">The path of the file</param>
    /// <returns><c>true</c> or <c>false</c>; <c>null</c> when the owner or the user is unknown</returns>
    private static bool? IsOwnedByProcess(string path)
    {
        return FileProbe.GetOwner(path) is { } owner && FileProbe.GetEffectiveUserId() is { } user ? owner == user : null;
    }

    /// <summary>
    /// Compacts the database and reports the result.
    /// </summary>
    /// <param name="directory">The storage directory</param>
    /// <param name="freeSpace">Returns the free bytes of the volume of a directory</param>
    /// <param name="logger">The logger</param>
    /// <param name="stdout">Standard output</param>
    /// <param name="cancellationToken">The cancellation token</param>
    /// <returns>The exit code</returns>
    private static async Task<int> CompactAsync(string directory, Func<string, long?> freeSpace, ILogger logger, TextWriter stdout, CancellationToken cancellationToken)
    {
        try
        {
            var result = await DatabaseCompactor.CompactAsync(directory, freeSpace, IsOwnedByProcess, cancellationToken).ConfigureAwait(false);

            return await ReportAsync(result, logger, stdout).ConfigureAwait(false);
        }
        catch (StoreException exception)
        {
            logger.CompactFailed(exception.IsBusy ? BusyText : exception.Message);

            return 1;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            logger.CompactInterrupted();

            return 1;
        }
    }

    #endregion // Methods
}