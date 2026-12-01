using Vandox.Backend.Maintenance;

namespace Vandox.Backend.Tests;

/// <summary>
/// Tests for <see cref="BackupCauseText"/>
/// </summary>
[TestClass]
public class BackupCauseTextTests
{
    #region Methods

    /// <summary>
    /// A value outside the defined causes is refused, naming the parameter.
    /// </summary>
    [TestMethod]
    public void BackupCauseTextOfUnknownCauseThrows()
    {
        // Act
        var exception = Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => BackupCauseText.Of((BackupCause)999), "an unknown cause");

        // Assert
        Assert.AreEqual("cause", exception.ParamName, "the parameter");
        Assert.AreEqual((BackupCause)999, exception.ActualValue, "the value");
    }

    #endregion // Methods
}