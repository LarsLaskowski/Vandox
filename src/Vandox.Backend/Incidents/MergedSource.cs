using Vandox.Core.Model;
using Vandox.Storage;

namespace Vandox.Backend.Incidents;

/// <summary>
/// One range of a merged read: holds at most one page of its records.
/// </summary>
internal sealed class MergedSource
{
    #region Fields

    private readonly RecordQuery _range;
    private readonly Queue<StoredRecord> _page = new();
    private DateTimeOffset _from;
    private long _after;
    private bool _exhausted;

    #endregion // Fields

    #region Constructors

    /// <summary>
    /// Initializes a new instance of the <see cref="MergedSource"/> class.
    /// </summary>
    /// <param name="range">The kind and the range</param>
    internal MergedSource(RecordQuery range)
    {
        ArgumentNullException.ThrowIfNull(range);

        _range = range;
        _from = range.From;
    }

    #endregion // Constructors

    #region Properties

    /// <summary>
    /// Gets the next record, or <c>null</c> when the page is empty; call <see cref="FillAsync"/> first.
    /// </summary>
    internal StoredRecord? Head => _page.TryPeek(out var head) ? head : null;

    #endregion // Properties

    #region Methods

    /// <summary>
    /// Reads the next page when the current one is used up and the range holds more.
    /// </summary>
    /// <param name="records">The reader of stored records</param>
    /// <param name="limit">The page size</param>
    /// <param name="cancellationToken">The cancellation token</param>
    /// <returns>A task that completes when the page is read</returns>
    /// <exception cref="StoreException">The store failed, or a page of records did not advance</exception>
    internal async Task FillAsync(IRecordReader records, int limit, CancellationToken cancellationToken)
    {
        if (_page.Count > 0 || _exhausted)
        {
            return;
        }

        var page = await records.RecordsAsync(new RecordQuery
                                              {
                                                  Kind = _range.Kind,
                                                  Source = _range.Source,
                                                  Name = _range.Name,
                                                  From = _from,
                                                  To = _range.To,
                                                  Limit = limit,
                                                  AfterId = _after
                                              },
                                              cancellationToken)
                                .ConfigureAwait(false);

        foreach (var record in page)
        {
            _page.Enqueue(record);
        }

        if (page.Count < limit)
        {
            _exhausted = true;

            return;
        }

        var last = page[^1];

        if (last.Record.CapturedAt < _from || (last.Record.CapturedAt == _from && last.Id <= _after))
        {
            throw new StoreException("store: reading records: page did not advance");
        }

        _from = last.Record.CapturedAt;
        _after = last.Id;
    }

    /// <summary>
    /// Takes the next record.
    /// </summary>
    /// <returns>The record</returns>
    internal StoredRecord Take()
    {
        return _page.Dequeue();
    }

    #endregion // Methods
}