using System.Globalization;

namespace Vandox.Core.Configuration;

/// <summary>
/// Configures the backups of the database.
/// </summary>
public sealed class BackupConfig
{
    #region Constants

    private const int MaxKeepDigits = 3;
    private const int MaxKeep = 100;
    private const int MaxIntervalDigits = 5;
    private const int MinIntervalHours = 1;
    private const int MaxIntervalHours = 168;

    #endregion // Constants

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

    /// <summary>
    /// Parses a number of backups to keep: one to three ASCII digits without a leading zero, from 1 to 100.
    /// </summary>
    /// <param name="text">The text</param>
    /// <param name="keep">The number; zero when the text is not valid</param>
    /// <returns><c>true</c> when the text is a number in range</returns>
    public static bool TryParseKeep(string text, out int keep)
    {
        keep = 0;

        if (text.Length is < 1 or > MaxKeepDigits || text[0] == '0' || text.All(char.IsAsciiDigit) == false)
        {
            return false;
        }

        var value = int.Parse(text, NumberStyles.None, CultureInfo.InvariantCulture);

        if (value > MaxKeep)
        {
            return false;
        }

        keep = value;

        return true;
    }

    /// <summary>
    /// Parses a backup interval: a whole number of minutes or hours of one to five ASCII digits, from one hour to 168 hours.
    /// </summary>
    /// <param name="text">The text</param>
    /// <param name="interval">The interval; zero when the text is not valid</param>
    /// <returns><c>true</c> when the text is an interval in range</returns>
    public static bool TryParseInterval(string text, out TimeSpan interval)
    {
        if (ConfigDuration.TryParse(text, MaxIntervalDigits, out var value) && value >= TimeSpan.FromHours(MinIntervalHours) && value <= TimeSpan.FromHours(MaxIntervalHours))
        {
            interval = value;

            return true;
        }

        interval = TimeSpan.Zero;

        return false;
    }

    /// <summary>
    /// Returns <see cref="Interval"/> as a time span.
    /// </summary>
    /// <returns>The interval</returns>
    /// <exception cref="FormatException"><see cref="Interval"/> is not valid; the loader refuses such a value</exception>
    public TimeSpan GetInterval()
    {
        if (TryParseInterval(Interval, out var interval))
        {
            return interval;
        }

        throw new FormatException("backup.interval is not a valid interval");
    }

    /// <summary>
    /// Returns <see cref="Keep"/> as a number.
    /// </summary>
    /// <returns>The number of backups to keep</returns>
    /// <exception cref="FormatException"><see cref="Keep"/> is not valid; the loader refuses such a value</exception>
    public int GetKeep()
    {
        if (TryParseKeep(Keep, out var keep))
        {
            return keep;
        }

        throw new FormatException("backup.keep is not a valid number");
    }

    #endregion // Methods
}