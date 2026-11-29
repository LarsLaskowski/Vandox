using Microsoft.Data.Sqlite;

using Vandox.Core.Incidents;
using Vandox.Storage;

namespace Vandox.Backend.Tests;

/// <summary>
/// An <see cref="IIncidentStore"/> over a real store that counts the saves, refuses them or fails the busy way, and fails when a save starts while another one runs.
/// </summary>
internal sealed class PassIncidentStore : IIncidentStore
{
    #region Fields

    private readonly IIncidentStore _inner;

    private int _inFlight;

    #endregion // Fields

    #region Constructors

    /// <summary>
    /// Initializes a new instance of the <see cref="PassIncidentStore"/> class.
    /// </summary>
    /// <param name="inner">The store that does the work</param>
    internal PassIncidentStore(IIncidentStore inner)
    {
        _inner = inner;
    }

    #endregion // Constructors

    #region Properties

    /// <summary>
    /// Gets or sets a value indicating whether every save is refused as an invalid incident.
    /// </summary>
    internal bool RefuseAll { get; set; }

    /// <summary>
    /// Gets or sets the number of the save that fails with SQLITE_BUSY, 0 for none.
    /// </summary>
    internal int BusyAtSave { get; set; }

    /// <summary>
    /// Gets the number of saves that were started.
    /// </summary>
    internal int Saves { get; private set; }

    /// <summary>
    /// Gets the highest number of saves that ran at once.
    /// </summary>
    internal int MaxInFlight { get; private set; }

    #endregion // Properties

    #region IIncidentStore

    /// <inheritdoc />
    public async Task<IncidentSaveResult> SaveIncidentAsync(Incident incident, DateTimeOffset savedAt, CancellationToken cancellationToken)
    {
        Saves++;
        _inFlight++;
        MaxInFlight = Math.Max(MaxInFlight, _inFlight);

        try
        {
            if (RefuseAll)
            {
                throw new InvalidIncidentException("store: invalid incident: refused by the test double");
            }

            if (Saves == BusyAtSave)
            {
                throw new StoreException("store: saving incident: database is locked", new SqliteException("database is locked", 5));
            }

            await Task.Yield();

            return await _inner.SaveIncidentAsync(incident, savedAt, cancellationToken);
        }
        finally
        {
            _inFlight--;
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<StoredIncident>> IncidentsAsync(IncidentQuery query, CancellationToken cancellationToken)
    {
        return _inner.IncidentsAsync(query, cancellationToken);
    }

    /// <inheritdoc />
    public Task<long> CountIncidentsAsync(CancellationToken cancellationToken)
    {
        return _inner.CountIncidentsAsync(cancellationToken);
    }

    #endregion // IIncidentStore
}