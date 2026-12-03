using Vandox.Backend.Maintenance;
using Vandox.Core.Configuration;

namespace Vandox.Backend.Tests;

/// <summary>
/// Tests for <see cref="BackupSettings"/>
/// </summary>
[TestClass]
public class BackupSettingsTests
{
    #region Methods

    /// <summary>
    /// Without <c>backup.directory</c> backups are off: there are no settings, whatever the other backup options say.
    /// </summary>
    [TestMethod]
    [TestCategory("AC5")]
    public void BackupSettingsFromConfigIsNullWithoutDirectory()
    {
        // Arrange
        var config = new BackendConfig();

        config.Backup.Interval = "12h";
        config.Backup.Keep = "3";

        // Act
        var settings = BackupSettings.FromConfig(config);

        // Assert
        Assert.IsNull(settings, "no settings without a backup directory");
    }

    /// <summary>
    /// With <c>backup.directory</c> the settings take the backup directory, interval and number to keep, the storage directory and <c>ingest.min_free</c>
    /// in bytes; the interval and the number to keep have their defaults of 24 hours and 7.
    /// </summary>
    /// <param name="interval">The value of <c>backup.interval</c>, empty for its default</param>
    /// <param name="keep">The value of <c>backup.keep</c>, empty for its default</param>
    /// <param name="minFree">The value of <c>ingest.min_free</c>, empty for its default</param>
    /// <param name="expectedHours">The expected interval in hours</param>
    /// <param name="expectedKeep">The expected number to keep</param>
    /// <param name="expectedMinFree">The expected free bytes that stay on the storage volume</param>
    [TestMethod]
    [TestCategory("AC5")]
    [DataRow("", "", "", 24, 7, 1L << 30)]
    [DataRow("10080m", "100", "2GiB", 168, 100, 2L << 30)]
    [DataRow("1h", "1", "0MiB", 1, 1, 0L)]
    public void BackupSettingsFromConfigReadsOptions(string interval, string keep, string minFree, int expectedHours, int expectedKeep, long expectedMinFree)
    {
        // Arrange
        var config = new BackendConfig();

        config.Backup.Directory = "/backups";
        config.Storage.Directory = "/data/vandox";
        config.Backup.Interval = interval.Length == 0 ? config.Backup.Interval : interval;
        config.Backup.Keep = keep.Length == 0 ? config.Backup.Keep : keep;
        config.Ingest.MinFree = minFree.Length == 0 ? config.Ingest.MinFree : minFree;

        // Act
        var settings = BackupSettings.FromConfig(config);

        // Assert
        Assert.IsNotNull(settings, "settings with a backup directory");
        Assert.AreEqual("/backups", settings.Directory, "the backup directory");
        Assert.AreEqual("/data/vandox", settings.StorageDirectory, "the storage directory");
        Assert.AreEqual(TimeSpan.FromHours(expectedHours), settings.Interval, "the interval");
        Assert.AreEqual(expectedKeep, settings.Keep, "the number to keep");
        Assert.AreEqual(expectedMinFree, settings.MinFreeBytes, "ingest.min_free in bytes");
    }

    #endregion // Methods
}