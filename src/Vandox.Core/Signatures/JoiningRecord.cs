namespace Vandox.Core.Signatures;

/// <summary>
/// A record that joins an event or opens one.
/// </summary>
/// <param name="RecordId">The record ID</param>
/// <param name="CapturedAt">The capture time</param>
/// <param name="Host">The host, empty for a kernel event</param>
/// <param name="AgentRecord">Whether the record's origin is not an import</param>
/// <param name="Live">Whether the record was stored live</param>
/// <param name="FromKernel">Whether the record is a kernel event</param>
internal readonly record struct JoiningRecord(long RecordId, DateTimeOffset CapturedAt, string Host, bool AgentRecord, bool Live, bool FromKernel);