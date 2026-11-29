using Vandox.Core.Model;

namespace Vandox.Core.Tests;

/// <summary>
/// Tests for <see cref="StorableTime"/>
/// </summary>
[TestClass]
public class StorableTimeTests
{
    #region Methods

    /// <summary>
    /// The bounds are the range of storage, which counts nanoseconds in a signed 64-bit number.
    /// </summary>
    [TestMethod]
    public void StorableTimeBoundsAreTheNanosecondRangeOfStorage()
    {
        // Arrange
        var epochTicks = DateTimeOffset.UnixEpoch.UtcTicks;

        // Act
        var minimum = (StorableTime.Min.UtcTicks - epochTicks) * 100;
        var maximum = (StorableTime.Max.UtcTicks - epochTicks) * 100;

        // Assert
        Assert.AreEqual(new DateTimeOffset(1677, 9, 21, 0, 12, 43, TimeSpan.Zero).AddTicks(1452242), StorableTime.Min, "minimum is 1677-09-21T00:12:43.1452242Z");
        Assert.AreEqual(new DateTimeOffset(2262, 4, 11, 23, 47, 16, TimeSpan.Zero).AddTicks(8547758), StorableTime.Max, "maximum is 2262-04-11T23:47:16.8547758Z");
        Assert.AreEqual(TimeSpan.Zero, StorableTime.Min.Offset, "minimum is UTC");
        Assert.AreEqual(TimeSpan.Zero, StorableTime.Max.Offset, "maximum is UTC");
        Assert.IsLessThan(0, minimum, "minimum is before the epoch");
        Assert.IsGreaterThan(long.MaxValue - 100, maximum, "maximum is the largest nanosecond count, rounded to ticks");
    }

    /// <summary>
    /// The bounds belong to the range, one tick outside does not.
    /// </summary>
    [TestMethod]
    public void StorableTimeContainsIncludesTheBoundsAndExcludesOneTickOutside()
    {
        // Act
        var atMinimum = StorableTime.Contains(StorableTime.Min);
        var atMaximum = StorableTime.Contains(StorableTime.Max);
        var beforeMinimum = StorableTime.Contains(StorableTime.Min.AddTicks(-1));
        var afterMaximum = StorableTime.Contains(StorableTime.Max.AddTicks(1));

        // Assert
        Assert.IsTrue(atMinimum, "the minimum is inside");
        Assert.IsTrue(atMaximum, "the maximum is inside");
        Assert.IsFalse(beforeMinimum, "one tick before the minimum is outside");
        Assert.IsFalse(afterMaximum, "one tick after the maximum is outside");
    }

    /// <summary>
    /// Ordinary times, the epoch and times in other offsets are compared by their UTC instant.
    /// </summary>
    [TestMethod]
    public void StorableTimeContainsComparesTheUtcInstant()
    {
        // Arrange
        var berlin = TimeSpan.FromHours(1);
        var justInside = new DateTimeOffset(StorableTime.Min.UtcTicks, TimeSpan.Zero).ToOffset(berlin);
        var justOutside = new DateTimeOffset(StorableTime.Min.UtcTicks - 1, TimeSpan.Zero).ToOffset(berlin);

        // Act and Assert
        Assert.IsTrue(StorableTime.Contains(DateTimeOffset.UnixEpoch), "the epoch is inside");
        Assert.IsTrue(StorableTime.Contains(new DateTimeOffset(2026, 3, 1, 12, 0, 0, berlin)), "an ordinary time is inside");
        Assert.IsTrue(StorableTime.Contains(justInside), "the minimum written in another offset is inside");
        Assert.IsFalse(StorableTime.Contains(justOutside), "one tick before the minimum in another offset is outside");
        Assert.IsFalse(StorableTime.Contains(DateTimeOffset.MinValue), "year 1 is outside");
        Assert.IsFalse(StorableTime.Contains(DateTimeOffset.MaxValue), "year 9999 is outside");
    }

    /// <summary>
    /// An instant inside the range moves by the span, forward, backward or not at all, and keeps its offset.
    /// </summary>
    [TestMethod]
    public void StorableTimeAddMovesAnOrdinaryInstantBySpan()
    {
        // Arrange
        var instant = new DateTimeOffset(2026, 3, 1, 12, 0, 0, TimeSpan.FromHours(1));

        // Act
        var forward = StorableTime.Add(instant, TimeSpan.FromDays(7));
        var backward = StorableTime.Add(instant, TimeSpan.FromHours(-1));
        var unchanged = StorableTime.Add(instant, TimeSpan.Zero);

        // Assert
        Assert.AreEqual(instant.AddDays(7), forward, "seven days later");
        Assert.AreEqual(instant.AddHours(-1), backward, "one hour earlier");
        Assert.AreEqual(instant, unchanged, "no span");
        Assert.AreEqual(instant.Offset, forward.Offset, "the offset is kept");
    }

    /// <summary>
    /// The result is clamped to the bounds: one tick inside stays, anything further out becomes the bound.
    /// </summary>
    [TestMethod]
    public void StorableTimeAddClampsToTheStorableRange()
    {
        // Act
        var toMaximum = StorableTime.Add(StorableTime.Max.AddTicks(-1), TimeSpan.FromTicks(1));
        var pastMaximum = StorableTime.Add(StorableTime.Max, TimeSpan.FromTicks(1));
        var toMinimum = StorableTime.Add(StorableTime.Min.AddTicks(1), TimeSpan.FromTicks(-1));
        var beforeMinimum = StorableTime.Add(StorableTime.Min, TimeSpan.FromTicks(-1));
        var farPastMaximum = StorableTime.Add(StorableTime.Max, TimeSpan.FromDays(7));
        var farBeforeMinimum = StorableTime.Add(StorableTime.Min, TimeSpan.FromDays(-7));

        // Assert
        Assert.AreEqual(StorableTime.Max, toMaximum, "the maximum itself is reached");
        Assert.AreEqual(StorableTime.Max, pastMaximum, "one tick past the maximum is the maximum");
        Assert.AreEqual(StorableTime.Min, toMinimum, "the minimum itself is reached");
        Assert.AreEqual(StorableTime.Min, beforeMinimum, "one tick before the minimum is the minimum");
        Assert.AreEqual(StorableTime.Max, farPastMaximum, "seven days past the maximum is the maximum");
        Assert.AreEqual(StorableTime.Min, farBeforeMinimum, "seven days before the minimum is the minimum");
    }

    /// <summary>
    /// Instants outside the range and the extreme spans never throw: the result is the nearest bound, or the range when the span leads back into it.
    /// </summary>
    [TestMethod]
    public void StorableTimeAddClampsInstantsAndSpansOfEveryExtent()
    {
        // Act
        var yearNineThousand = StorableTime.Add(DateTimeOffset.MaxValue, TimeSpan.FromDays(7));
        var yearOne = StorableTime.Add(DateTimeOffset.MinValue, TimeSpan.FromHours(-1));
        var longestForward = StorableTime.Add(StorableTime.Min, TimeSpan.MaxValue);
        var longestBackward = StorableTime.Add(StorableTime.Max, TimeSpan.MinValue);
        var yearOneForward = StorableTime.Add(DateTimeOffset.MinValue, TimeSpan.FromHours(1));
        var yearNineThousandBackward = StorableTime.Add(DateTimeOffset.MaxValue, TimeSpan.FromHours(-1));
        var yearOneLongest = StorableTime.Add(DateTimeOffset.MinValue, TimeSpan.MaxValue);

        // Assert
        Assert.AreEqual(StorableTime.Max, yearNineThousand, "year 9999 plus seven days");
        Assert.AreEqual(StorableTime.Min, yearOne, "year 1 minus one hour");
        Assert.AreEqual(StorableTime.Max, longestForward, "the longest span forward");
        Assert.AreEqual(StorableTime.Min, longestBackward, "the longest span backward");
        Assert.AreEqual(StorableTime.Min, yearOneForward, "year 1 plus one hour is still before the minimum");
        Assert.AreEqual(StorableTime.Max, yearNineThousandBackward, "year 9999 minus one hour is still after the maximum");
        Assert.AreEqual(StorableTime.Max, yearOneLongest, "year 1 plus the longest span");
    }

    #endregion // Methods
}