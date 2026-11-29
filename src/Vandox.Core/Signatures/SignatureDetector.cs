using System.Text.RegularExpressions;

using Vandox.Core.Incidents;
using Vandox.Core.LogParsing;
using Vandox.Core.Model;

namespace Vandox.Core.Signatures;

/// <summary>
/// Matches stored log lines against a catalog and merges the copies of one event.
/// </summary>
public sealed class SignatureDetector
{
    #region Constants

    /// <summary>
    /// The most events open at one time.
    /// </summary>
    internal const int MaxOpenEvents = 1024;

    /// <summary>
    /// The most record IDs kept per event.
    /// </summary>
    internal const int MaxRecordIds = 256;

    /// <summary>
    /// The most UTF-8 bytes of a text field.
    /// </summary>
    internal const int MaxTextBytes = ModelLimits.MaxShortTextBytes;

    #endregion // Constants

    #region Fields

    /// <summary>
    /// The time after the first line of an event in which a copy still joins it.
    /// </summary>
    internal static readonly TimeSpan MergeWindow = TimeSpan.FromSeconds(60);

    private readonly SignatureCatalog _catalog;
    private readonly Queue<OpenEvent> _open = new();
    private readonly Dictionary<SignatureKey, List<OpenEvent>> _byKey = [];
    private readonly Dictionary<Signature, List<OpenEvent>> _kernelOpened = [];
    private DateTimeOffset? _previous;
    private bool _complete;

    #endregion // Fields

    #region Constructors

    /// <summary>
    /// Creates a detector.
    /// </summary>
    /// <param name="catalog">The catalog to detect</param>
    public SignatureDetector(SignatureCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);

        _catalog = catalog;
    }

    #endregion // Constructors

    #region Methods

    /// <summary>
    /// Takes the next record, with its stored live flag, and adds the events that are closed by it.
    /// </summary>
    /// <param name="recordId">The ID of the record</param>
    /// <param name="record">The record</param>
    /// <param name="live">Whether the record was stored live</param>
    /// <param name="closed">Receives the closed events</param>
    /// <exception cref="ArgumentNullException">record or closed is null</exception>
    /// <exception cref="InvalidOperationException">A log line or kernel event before the previous one, or after Complete</exception>
    public void Add(long recordId, DataRecord record, bool live, ICollection<DetectedEvent> closed)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentNullException.ThrowIfNull(closed);

        RequireNotComplete();

        var agentRecord = record.Origin != RecordOrigin.Import;

        switch (record.Data)
        {
            case LogLine line:
                {
                    AddLine(recordId, record, line, agentRecord, live, closed);
                }
                break;

            case KernelEvent kernel:
                {
                    AddKernelEvent(recordId, record, kernel, agentRecord, live, closed);
                }
                break;
        }
    }

    /// <summary>
    /// Takes the next record and adds the events that are closed by it.
    /// </summary>
    /// <param name="recordId">The ID of the record</param>
    /// <param name="record">The record</param>
    /// <param name="closed">Receives the closed events</param>
    /// <exception cref="ArgumentNullException">record or closed is null</exception>
    /// <exception cref="InvalidOperationException">A log line before the previous one, or after Complete</exception>
    public void Add(long recordId, DataRecord record, ICollection<DetectedEvent> closed)
    {
        Add(recordId, record, false, closed);
    }

    /// <summary>
    /// Closes every open event and marks the detector complete.
    /// </summary>
    /// <param name="closed">Receives the closed events</param>
    /// <exception cref="InvalidOperationException">Called after Complete</exception>
    public void Complete(ICollection<DetectedEvent> closed)
    {
        ArgumentNullException.ThrowIfNull(closed);

        RequireNotComplete();

        _complete = true;

        while (_open.Count > 0)
        {
            CloseOldest(closed);
        }
    }

    /// <summary>
    /// Matches a line against the conditions of a signature.
    /// </summary>
    /// <param name="signature">The signature</param>
    /// <param name="source">The source of the record</param>
    /// <param name="line">The line</param>
    /// <returns>The match of the pattern, <see cref="Match.Empty"/> when there is no pattern, or <c>null</c> when a condition fails</returns>
    private static Match? MatchLine(Signature signature, string source, LogLine line)
    {
        var origin = (signature.Programs.Count == 0 && signature.Sources.Count == 0) || signature.Programs.Contains(line.Program) || signature.Sources.Contains(source);
        var eventHolds = signature.Events.Count == 0 || signature.Events.Contains(line.Event);

        if (origin && eventHolds)
        {
            return MatchMessage(signature, line.Message);
        }

        return null;
    }

    /// <summary>
    /// Matches the message condition of a signature.
    /// </summary>
    /// <param name="signature">The signature</param>
    /// <param name="message">The message</param>
    /// <returns>The match, <see cref="Match.Empty"/> when there is no pattern, or <c>null</c> when the pattern does not match</returns>
    private static Match? MatchMessage(Signature signature, string message)
    {
        if (signature.Pattern is null)
        {
            return Match.Empty;
        }

        var match = signature.Pattern.Match(message);

        return match.Success ? match : null;
    }

    /// <summary>
    /// Converts the fields of a signature from a match.
    /// </summary>
    /// <param name="signature">The signature</param>
    /// <param name="match">The match</param>
    /// <returns>The values in the order of the signature's fields</returns>
    private static FieldValue[] ReadFields(Signature signature, Match match)
    {
        var values = new FieldValue[signature.Fields.Count];

        for (var index = 0; index < values.Length; index++)
        {
            var field = signature.Fields[index];
            var group = match.Groups[field.Name];

            if (group.Success && group.Length > 0)
            {
                values[index] = Convert(field.Type, group.Value);
            }
        }

        return values;
    }

    /// <summary>
    /// Converts captured text into a field value.
    /// </summary>
    /// <param name="type">The field type</param>
    /// <param name="text">The captured text</param>
    /// <returns>The value, absent when the text does not convert</returns>
    private static FieldValue Convert(SignatureFieldType type, string text)
    {
        long number;

        switch (type)
        {
            case SignatureFieldType.Integer:
                {
                    return NumberGuard.TryInteger(text, out number) ? new FieldValue(null, number, true) : default;
                }
            case SignatureFieldType.Kibibytes:
                {
                    return NumberGuard.TryKibibytes(text, out number) ? new FieldValue(null, number, true) : default;
                }
            default:
                {
                    return new FieldValue(Utf8Text.Cut(text, MaxTextBytes, out _), 0, false);
                }
        }
    }

    /// <summary>
    /// Returns the ID of the catalog signature a kernel event stands for.
    /// </summary>
    /// <param name="kernel">The kernel event</param>
    /// <returns>The ID, or <c>null</c> when the event is no kill and no boot with a boot time</returns>
    private static string? KernelSignatureId(KernelEvent kernel)
    {
        if (kernel.Type == KernelEvent.TypeOomKill && kernel.OomKill is not null)
        {
            return IncidentSignatures.OomKill;
        }

        if (kernel.Type == KernelEvent.TypeBoot && kernel.Boot?.BootedAt is not null)
        {
            return IncidentSignatures.Boot;
        }

        return null;
    }

    /// <summary>
    /// Converts the fields of a kernel event; a value the event does not carry is absent.
    /// </summary>
    /// <param name="signature">The signature</param>
    /// <param name="kernel">The kernel event</param>
    /// <returns>The values in the order of the signature's fields</returns>
    private static FieldValue[] KernelFields(Signature signature, KernelEvent kernel)
    {
        var values = new FieldValue[signature.Fields.Count];
        var kill = kernel.OomKill;

        if (kill is null)
        {
            return values;
        }

        for (var index = 0; index < values.Length; index++)
        {
            values[index] = signature.Fields[index].Name switch
                            {
                                "victim_pid" => new FieldValue(null, kill.VictimPid, true),
                                "victim_command" => KernelCommand(kill.VictimCommand),
                                "anon_rss_bytes" when kill.AnonRssBytes is <= (ulong)long.MaxValue => new FieldValue(null, (long)kill.AnonRssBytes.Value, true),
                                "oom_score_adj" when kill.OomScoreAdj is not null => new FieldValue(null, kill.OomScoreAdj.Value, true),
                                _ => default
                            };
        }

        return values;
    }

    /// <summary>
    /// Converts the victim of a kernel event: an empty or unnamed victim is absent, the text is cut as a log line's.
    /// </summary>
    /// <param name="command">The victim's command</param>
    /// <returns>The value</returns>
    private static FieldValue KernelCommand(string command)
    {
        if (command.Length == 0 || command == "(unnamed)")
        {
            return default;
        }

        return new FieldValue(Utf8Text.Cut(command, MaxTextBytes, out _), 0, false);
    }

    /// <summary>
    /// Tells whether the fields present on both sides are equal; an absent value is compatible with any.
    /// </summary>
    /// <param name="first">The values of one side</param>
    /// <param name="second">The values of the other side</param>
    /// <returns><c>true</c> when no field present on both sides differs</returns>
    private static bool Compatible(IReadOnlyList<FieldValue> first, IReadOnlyList<FieldValue> second)
    {
        for (var index = 0; index < first.Count; index++)
        {
            var left = first[index];
            var right = second[index];

            if ((left.Text is not null || left.IsNumber) && (right.Text is not null || right.IsNumber) && left != right)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Takes a log line.
    /// </summary>
    /// <param name="recordId">The ID of the record</param>
    /// <param name="record">The record</param>
    /// <param name="line">The line</param>
    /// <param name="agentRecord">Whether the record's origin is not an import</param>
    /// <param name="live">Whether the record was stored live</param>
    /// <param name="closed">Receives the closed events</param>
    private void AddLine(long recordId, DataRecord record, LogLine line, bool agentRecord, bool live, ICollection<DetectedEvent> closed)
    {
        Advance(record.CapturedAt, closed);

        foreach (var signature in _catalog.Signatures)
        {
            var match = MatchLine(signature, record.Source, line);

            if (match is not null)
            {
                Join(new SignatureKey(signature, ReadFields(signature, match)), new JoiningRecord(recordId, record.CapturedAt, line.Host, agentRecord, live, false), closed);
            }
        }
    }

    /// <summary>
    /// Takes a kernel event as the catalog's event of the same kind; an event the catalog has no signature for is skipped.
    /// </summary>
    /// <param name="recordId">The ID of the record</param>
    /// <param name="record">The record</param>
    /// <param name="kernel">The kernel event</param>
    /// <param name="agentRecord">Whether the record's origin is not an import</param>
    /// <param name="live">Whether the record was stored live</param>
    /// <param name="closed">Receives the closed events</param>
    private void AddKernelEvent(long recordId, DataRecord record, KernelEvent kernel, bool agentRecord, bool live, ICollection<DetectedEvent> closed)
    {
        var signatureId = KernelSignatureId(kernel);

        if (signatureId is null)
        {
            return;
        }

        var signature = _catalog.Signatures.FirstOrDefault(candidate => candidate.Id == signatureId);

        if (signature is null)
        {
            return;
        }

        Advance(record.CapturedAt, closed);

        var key = new SignatureKey(signature, KernelFields(signature, kernel));

        Join(key, new JoiningRecord(recordId, record.CapturedAt, string.Empty, agentRecord, live, true), closed);
    }

    /// <summary>
    /// Checks the capture order and closes the events whose window has passed.
    /// </summary>
    /// <param name="capturedAt">The capture time of the record</param>
    /// <param name="closed">Receives the closed events</param>
    private void Advance(DateTimeOffset capturedAt, ICollection<DetectedEvent> closed)
    {
        if (_previous is not null && capturedAt < _previous.Value)
        {
            throw new InvalidOperationException("signature detection: lines must be added in capture order");
        }

        _previous = capturedAt;

        CloseExpired(capturedAt, closed);
    }

    /// <summary>
    /// Refuses use after completion.
    /// </summary>
    private void RequireNotComplete()
    {
        if (_complete)
        {
            throw new InvalidOperationException("signature detection: already complete");
        }
    }

    /// <summary>
    /// Closes the events whose window has passed, oldest first. The check is a subtraction, which cannot overflow.
    /// </summary>
    /// <param name="capturedAt">The capture time of the current line</param>
    /// <param name="closed">Receives the closed events</param>
    private void CloseExpired(DateTimeOffset capturedAt, ICollection<DetectedEvent> closed)
    {
        while (_open.Count > 0 && capturedAt - _open.Peek().CapturedAt > MergeWindow)
        {
            CloseOldest(closed);
        }
    }

    /// <summary>
    /// Closes the oldest open event.
    /// </summary>
    /// <param name="closed">Receives the closed event</param>
    private void CloseOldest(ICollection<DetectedEvent> closed)
    {
        var oldest = _open.Dequeue();
        var candidates = _byKey[oldest.Key];

        candidates.Remove(oldest);

        if (candidates.Count == 0)
        {
            _byKey.Remove(oldest.Key);
        }

        if (_kernelOpened.TryGetValue(oldest.Key.Signature, out var kernelOpened) && kernelOpened.Remove(oldest) && kernelOpened.Count == 0)
        {
            _kernelOpened.Remove(oldest.Key.Signature);
        }

        closed.Add(oldest.ToDetected());
    }

    /// <summary>
    /// Adds a record to the oldest compatible open event, or opens an event. A record joins the oldest open event of its exact key;
    /// failing that, and for every kernel event, the oldest open event of its signature whose fields are equal where both sides have one.
    /// </summary>
    /// <param name="key">The signature and the field values</param>
    /// <param name="joining">The record</param>
    /// <param name="closed">Receives an event closed to make room</param>
    private void Join(SignatureKey key, JoiningRecord joining, ICollection<DetectedEvent> closed)
    {
        var target = FindTarget(key, joining.Host, joining.FromKernel);

        if (target is not null)
        {
            target.Join(joining.Host, joining.RecordId, joining.AgentRecord, joining.Live);

            return;
        }

        if (_open.Count >= MaxOpenEvents)
        {
            CloseOldest(closed);
        }

        var opened = new OpenEvent(key, joining.Host, joining.CapturedAt, joining.RecordId, joining.AgentRecord, joining.Live);

        _open.Enqueue(opened);

        if (_byKey.TryGetValue(key, out var existing))
        {
            existing.Add(opened);
        }
        else
        {
            _byKey[key] = [opened];
        }

        if (joining.FromKernel)
        {
            if (_kernelOpened.TryGetValue(key.Signature, out var kernelOpened))
            {
                kernelOpened.Add(opened);
            }
            else
            {
                _kernelOpened[key.Signature] = [opened];
            }
        }
    }

    /// <summary>
    /// Finds the open event a record joins.
    /// </summary>
    /// <param name="key">The signature and the field values</param>
    /// <param name="host">The host of the record</param>
    /// <param name="fromKernel">Whether the record is a kernel event</param>
    /// <returns>The event, or <c>null</c> when the record opens one</returns>
    private OpenEvent? FindTarget(SignatureKey key, string host, bool fromKernel)
    {
        if (fromKernel == false && _byKey.TryGetValue(key, out var candidates))
        {
            var exact = candidates.Find(candidate => candidate.AcceptsHost(host));

            if (exact is not null)
            {
                return exact;
            }
        }

        if (fromKernel)
        {
            return _open.FirstOrDefault(candidate => ReferenceEquals(candidate.Key.Signature, key.Signature) && candidate.AcceptsHost(host) && Compatible(candidate.Key.Values, key.Values));
        }

        return _kernelOpened.TryGetValue(key.Signature, out var kernelOpened)
                   ? kernelOpened.Find(candidate => candidate.AcceptsHost(host) && Compatible(candidate.Key.Values, key.Values))
                   : null;
    }

    #endregion // Methods
}