using Microsoft.Extensions.Time.Testing;

namespace Vandox.Backend.Tests;

/// <summary>
/// A fake clock that runs an action of the test each time the code under test reads the time, so a test changes the file system at a point of an
/// operation it cannot reach otherwise.
/// </summary>
internal sealed class ReadHookClock : FakeTimeProvider
{
    #region Fields

    /// <summary>
    /// The action run before each read of the time.
    /// </summary>
    private readonly Action _onRead;

    #endregion // Fields

    #region Constructors

    /// <summary>
    /// Initializes a new instance of the <see cref="ReadHookClock" /> class.
    /// </summary>
    /// <param name="start">The time of the clock</param>
    /// <param name="onRead">The action run before each read of the time</param>
    internal ReadHookClock(DateTimeOffset start, Action onRead)
        : base(start)
    {
        _onRead = onRead;
    }

    #endregion // Constructors

    #region TimeProvider

    /// <inheritdoc/>
    public override DateTimeOffset GetUtcNow()
    {
        _onRead();

        return base.GetUtcNow();
    }

    #endregion // TimeProvider
}