using Vandox.Core.Configuration;

namespace Vandox.Core.Tests;

/// <summary>
/// Tests for <see cref="BackupConfig"/>
/// </summary>
[TestClass]
public class BackupConfigTests
{
    #region Methods

    /// <summary>
    /// One to three ASCII digits without a leading zero from 1 to 100 are a number of backups to keep; anything else is refused with zero.
    /// </summary>
    /// <param name="text">The text</param>
    /// <param name="valid">Whether the text is accepted</param>
    /// <param name="expected">The expected number</param>
    [TestMethod]
    [TestCategory("AC5")]
    [DataRow("1", true, 1)]
    [DataRow("7", true, 7)]
    [DataRow("10", true, 10)]
    [DataRow("99", true, 99)]
    [DataRow("100", true, 100)]
    [DataRow("0", false, 0)]
    [DataRow("101", false, 0)]
    [DataRow("999", false, 0)]
    [DataRow("1000", false, 0)]
    [DataRow("07", false, 0)]
    [DataRow("007", false, 0)]
    [DataRow("00", false, 0)]
    [DataRow("+7", false, 0)]
    [DataRow("-1", false, 0)]
    [DataRow(" 7", false, 0)]
    [DataRow("7 ", false, 0)]
    [DataRow("7.0", false, 0)]
    [DataRow("1e2", false, 0)]
    [DataRow("seven", false, 0)]
    [DataRow("", false, 0)]
    public void BackupConfigParsesKeep(string text, bool valid, int expected)
    {
        // Act
        var parsed = BackupConfig.TryParseKeep(text, out var keep);

        // Assert
        Assert.AreEqual(valid, parsed, $"TryParseKeep(\"{text}\") result");
        Assert.AreEqual(expected, keep, $"TryParseKeep(\"{text}\") number");
    }

    /// <summary>
    /// Digits of other scripts are not ASCII digits and are refused.
    /// </summary>
    [TestMethod]
    [TestCategory("AC5")]
    public void BackupConfigRefusesKeepWithNonAsciiDigits()
    {
        // Arrange
        string[] texts = [char.ConvertFromUtf32(0xFF17), char.ConvertFromUtf32(0x0667), "1" + char.ConvertFromUtf32(0xFF10)];

        // Act
        var accepted = texts.Where(text => BackupConfig.TryParseKeep(text, out _)).ToList();

        // Assert
        Assert.IsEmpty(accepted, "full-width and Arabic-Indic digits are refused");
    }

    /// <summary>
    /// The defaults are 24 hours and seven backups, set values are read, and a value the loader would refuse cannot be read.
    /// </summary>
    [TestMethod]
    [TestCategory("AC5")]
    public void BackupConfigReadsIntervalAndKeep()
    {
        // Arrange
        var defaults = new BackupConfig();
        var custom = new BackupConfig
                     {
                         Directory = "/backups",
                         Interval = "90m",
                         Keep = "3"
                     };
        var broken = new BackupConfig
                     {
                         Interval = "daily",
                         Keep = "07"
                     };

        // Act
        var defaultInterval = defaults.GetInterval();
        var defaultKeep = defaults.GetKeep();
        var customInterval = custom.GetInterval();
        var customKeep = custom.GetKeep();

        // Assert
        Assert.IsNull(defaults.Directory, "backups are off by default");
        Assert.AreEqual(TimeSpan.FromHours(24), defaultInterval, "default interval");
        Assert.AreEqual(7, defaultKeep, "default number of backups kept");
        Assert.AreEqual(TimeSpan.FromMinutes(90), customInterval, "interval 90m");
        Assert.AreEqual(3, customKeep, "keep 3");
        Assert.ThrowsExactly<FormatException>(() => broken.GetInterval(), "an interval the loader refuses");
        Assert.ThrowsExactly<FormatException>(() => broken.GetKeep(), "a number the loader refuses");
    }

    #endregion // Methods
}