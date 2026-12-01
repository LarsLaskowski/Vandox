namespace Vandox.Core.Configuration;

/// <summary>
/// Configures the backups of the database.
/// </summary>
public sealed class BackupConfig
{
    #region Properties

    /// <summary>
    /// Gets or sets the directory the backups are written to: an absolute, clean path; <c>null</c> switches backups off.
    /// </summary>
    [ConfigKey("directory")]
    public string? Directory { get; set; }

    /// <summary>
    /// Gets or sets the time between two backups, such as <c>24h</c>.
    /// </summary>
    [ConfigKey("interval")]
    public string Interval { get; set; } = "24h";

    /// <summary>
    /// Gets or sets the number of backups kept, such as <c>7</c>.
    /// </summary>
    [ConfigKey("keep")]
    public string Keep { get; set; } = "7";

    #endregion // Properties

    #region Methods

    // Skeleton: removed with the implementation
#pragma warning disable RH2003, S2325

    /// <summary>
    /// Parses a number of backups to keep: one to three ASCII digits without a leading zero, from 1 to 100.
    /// </summary>
    /// <param name="text">The text</param>
    /// <param name="keep">The number; zero when the text is not valid</param>
    /// <returns><c>true</c> when the text is a number in range</returns>
    public static bool TryParseKeep(string text, out int keep)
    {
        throw new NotImplementedException();
    }

    /// <summary>
    /// Returns <see cref="Interval"/> as a time span.
    /// </summary>
    /// <returns>The interval</returns>
    /// <exception cref="FormatException"><see cref="Interval"/> is not valid; the loader refuses such a value</exception>
    public TimeSpan GetInterval()
    {
        throw new NotImplementedException();
    }

    /// <summary>
    /// Returns <see cref="Keep"/> as a number.
    /// </summary>
    /// <returns>The number of backups to keep</returns>
    /// <exception cref="FormatException"><see cref="Keep"/> is not valid; the loader refuses such a value</exception>
    public int GetKeep()
    {
        throw new NotImplementedException();
    }

#pragma warning restore RH2003, S2325

    #endregion // Methods
}