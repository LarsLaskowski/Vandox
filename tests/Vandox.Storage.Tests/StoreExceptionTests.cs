using Microsoft.Data.Sqlite;

namespace Vandox.Storage.Tests;

/// <summary>
/// Tests for <see cref="StoreException"/>
/// </summary>
[TestClass]
public class StoreExceptionTests
{
    #region Methods

    /// <summary>
    /// A store error reports busy for SQLite code 5 and full for code 13, and neither without a SQLite cause or for another code.
    /// </summary>
    /// <param name="code">The SQLite error code of the cause, or <c>0</c> for no cause, or <c>-1</c> for a cause that is no SQLite error</param>
    /// <param name="busy">The expected value of <see cref="StoreException.IsBusy"/></param>
    /// <param name="full">The expected value of <see cref="StoreException.IsFull"/></param>
    [TestMethod]
    [TestCategory("AC4")]
    [DataRow(5, true, false)]
    [DataRow(13, false, true)]
    [DataRow(1, false, false)]
    [DataRow(0, false, false)]
    [DataRow(-1, false, false)]
    public void StoreExceptionReportsBusyAndFullFromSqliteCode(int code, bool busy, bool full)
    {
        // Arrange
        var exception = code switch
                        {
                            0 => new StoreException("store: test"),
                            -1 => new StoreException("store: test", new IOException("cause")),
                            _ => new StoreException("store: test", new SqliteException("cause", code))
                        };

        // Act
        var actualBusy = exception.IsBusy;
        var actualFull = exception.IsFull;

        // Assert
        Assert.AreEqual(busy, actualBusy, $"IsBusy for code {code}");
        Assert.AreEqual(full, actualFull, $"IsFull for code {code}");
    }

    #endregion // Methods
}