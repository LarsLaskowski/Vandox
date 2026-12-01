using Vandox.Core.IO;

namespace Vandox.Backend.Maintenance;

/// <summary>
/// The probes of the volumes that the backup runner reads; replaced in tests.
/// </summary>
public sealed class BackupProbes
{
    #region Properties

    /// <summary>
    /// Gets the probe of the free bytes of a directory.
    /// </summary>
    public Func<string, long?> FreeSpace { get; init; } = Ingest.FreeSpace.Probe;

    /// <summary>
    /// Gets the probe of the device of a directory.
    /// </summary>
    public Func<string, long?> Device { get; init; } = FileProbe.GetDevice;

    /// <summary>
    /// Gets the probe of the total bytes of the volume of a directory.
    /// </summary>
    public Func<string, long?> TotalSize { get; init; } = Ingest.FreeSpace.TotalProbe;

    #endregion // Properties
}