using System.Globalization;

using Microsoft.Data.Sqlite;

using Vandox.Core.Model;

namespace Vandox.Storage;

/// <summary>
/// The SQL of the live incident pass: the cursor, the touches of the agent's records and the windows of the stored incidents.
/// </summary>
internal static class LiveIncidentQueries
{
    #region Constants

    /// <summary>
    /// The <c>meta</c> key of the cursor.
    /// </summary>
    internal const string CursorKey = "live_incident_after_id";

    /// <summary>
    /// The most touches one read returns.
    /// </summary>
    internal const int MaxTouchLimit = 1000;

    /// <summary>
    /// Reads the touches: the agent's records above the cursor up to the highest ID, with the span of a gap and whether the record may be a kill.
    /// </summary>
    internal const string ReadTouches = "SELECT r.id, r.captured_at, r.kind, "
                                        + "CASE WHEN r.kind = 'gap' AND json_valid(r.data) THEN json_extract(r.data, '$.from') END, "
                                        + "CASE WHEN r.kind = 'gap' AND json_valid(r.data) THEN json_extract(r.data, '$.to') END, "
                                        + "(r.kind = 'kernel_event' AND json_valid(r.data) AND json_extract(r.data, '$.type') = 'oom_kill') "
                                        + "OR (r.kind = 'log_line' AND EXISTS (SELECT 1 FROM log_lines l WHERE l.record_id = r.id AND l.program = 'kernel' AND instr(l.message, 'Killed process ') > 0)) "
                                        + "FROM records r WHERE r.origin = 'agent' AND r.id > $above AND r.id <= $atMost ORDER BY r.id LIMIT $limit";

    /// <summary>
    /// Reads the windows of the incidents that overlap a range.
    /// </summary>
    internal const string ReadWindows = "SELECT id, started_at, ended_at FROM incidents WHERE started_at < $to AND ended_at > $from ORDER BY started_at, id LIMIT $limit";

    #endregion // Constants

    #region Fields

    private static readonly TimeSpan _gapBefore = TimeSpan.FromDays(7);
    private static readonly TimeSpan _gapAfter = TimeSpan.FromHours(1) + TimeSpan.FromTicks(1);

    #endregion // Fields

    #region Methods

    /// <summary>
    /// Validates a touch query.
    /// </summary>
    /// <param name="query">The query</param>
    /// <exception cref="InvalidQueryException">The limit is outside 1 to 1,000</exception>
    internal static void Validate(IncidentTouchQuery query)
    {
        RecordQueries.Require(query.Limit >= 1 && query.Limit <= MaxTouchLimit, $"limit must be between 1 and {MaxTouchLimit}");
    }

    /// <summary>
    /// Returns the parameters of the touch read.
    /// </summary>
    /// <param name="query">The validated query</param>
    /// <returns>The parameters</returns>
    internal static Dictionary<string, object> TouchParameters(IncidentTouchQuery query)
    {
        return new Dictionary<string, object>
               {
                   ["$above"] = query.AboveId,
                   ["$atMost"] = query.AtMostId,
                   ["$limit"] = (long)query.Limit
               };
    }

    /// <summary>
    /// Returns the parameters of the window read.
    /// </summary>
    /// <param name="query">The validated query</param>
    /// <returns>The parameters</returns>
    internal static Dictionary<string, object> WindowParameters(IncidentQuery query)
    {
        return new Dictionary<string, object>
               {
                   ["$from"] = StorageTime.ToNanoseconds(query.From),
                   ["$to"] = StorageTime.ToNanoseconds(query.To),
                   ["$limit"] = (long)query.Limit
               };
    }

    /// <summary>
    /// Reads a touch row. A log line or metric spans its capture time and one tick; a gap spans its own time span cut to the band
    /// from 7 days before to 1 hour and a tick after its capture time, the band of the timeline's gap read. A span that cannot be read,
    /// or that has no overlap with the band, falls back to the capture time.
    /// </summary>
    /// <param name="reader">The reader, positioned on a row of <see cref="ReadTouches"/></param>
    /// <returns>The touch</returns>
    internal static IncidentTouch ReadTouch(SqliteDataReader reader)
    {
        var captured = StorageTime.FromNanoseconds(reader.GetInt64(1));
        var start = captured;
        var end = StorableTime.Add(captured, TimeSpan.FromTicks(1));

        if (reader.GetString(2) == RecordKind.Gap && TryParse(reader, 3, out var from) && TryParse(reader, 4, out var to))
        {
            var bandStart = StorableTime.Add(captured, -_gapBefore);
            var bandEnd = StorableTime.Add(captured, _gapAfter);
            var clippedStart = from > bandStart ? from : bandStart;
            var clippedEnd = to < bandEnd ? to : bandEnd;

            if (clippedStart < clippedEnd)
            {
                start = clippedStart;
                end = clippedEnd;
            }
        }

        return new IncidentTouch
               {
                   Id = reader.GetInt64(0),
                   Start = start,
                   End = end,
                   MayBeKill = reader.GetInt64(5) != 0
               };
    }

    /// <summary>
    /// Reads a window row.
    /// </summary>
    /// <param name="reader">The reader, positioned on a row of <see cref="ReadWindows"/></param>
    /// <returns>The window</returns>
    internal static IncidentWindow ReadWindow(SqliteDataReader reader)
    {
        return new IncidentWindow
               {
                   Id = reader.GetInt64(0),
                   Start = StorageTime.FromNanoseconds(reader.GetInt64(1)),
                   End = StorageTime.FromNanoseconds(reader.GetInt64(2))
               };
    }

    /// <summary>
    /// Reads an instant of a gap's document.
    /// </summary>
    /// <param name="reader">The reader</param>
    /// <param name="ordinal">The column</param>
    /// <param name="instant">Receives the instant</param>
    /// <returns><c>true</c> when the column holds a text that is an instant</returns>
    private static bool TryParse(SqliteDataReader reader, int ordinal, out DateTimeOffset instant)
    {
        instant = default;

        return reader.IsDBNull(ordinal) == false
               && reader.GetFieldType(ordinal) == typeof(string)
               && DateTimeOffset.TryParse(reader.GetString(ordinal), CultureInfo.InvariantCulture, DateTimeStyles.None, out instant);
    }

    #endregion // Methods
}