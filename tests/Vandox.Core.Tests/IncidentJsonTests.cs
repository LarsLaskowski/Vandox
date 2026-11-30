using System.Text.Json;

using Vandox.Core.Incidents;

namespace Vandox.Core.Tests;

/// <summary>
/// Tests for <see cref="IncidentJson"/>
/// </summary>
[TestClass]
public class IncidentJsonTests
{
    #region Methods

    /// <summary>
    /// A document stored without the mark reads as detected after the fact, and one with the mark keeps it.
    /// </summary>
    [TestMethod]
    [TestCategory("AC3")]
    public void IncidentJsonWithoutMarkReadsAfterTheFact()
    {
        // Arrange
        const string storedWithoutMark = "{\"kill_count\":2}";
        const string storedWithMark = "{\"kill_count\":2,\"detected_live\":true}";

        // Act
        var withoutMark = JsonSerializer.Deserialize<Incident>(storedWithoutMark, IncidentJson.Options);
        var withMark = JsonSerializer.Deserialize<Incident>(storedWithMark, IncidentJson.Options);

        // Assert
        Assert.IsNotNull(withoutMark, "the document without the mark is read");
        Assert.IsNotNull(withMark, "the document with the mark is read");
        Assert.AreEqual(2L, withoutMark.KillCount, "the other fields are read");
        Assert.IsFalse(withoutMark.DetectedLive, "an incident stored without a mark reads as after the fact");
        Assert.IsTrue(withMark.DetectedLive, "a stored live mark is kept");
    }

    #endregion // Methods
}