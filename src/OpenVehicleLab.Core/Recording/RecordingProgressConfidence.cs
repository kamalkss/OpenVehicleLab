namespace OpenVehicleLab.Core.Recording;

/// <summary>
/// Confidence classification for the committed progress counters reported in <see cref="RecordingResult"/>.
/// </summary>
public enum RecordingProgressConfidence
{
    /// <summary>All submitted batches were explicitly acknowledged by the writer with valid receipts.</summary>
    Acknowledged = 0,

    /// <summary>
    /// One or more appends had ambiguous acknowledgement, but the writer terminated cleanly and
    /// persisted progress was authoritatively reconciled from the store via <see cref="ISessionInspector"/>.
    /// </summary>
    ReconciledFromStore = 1,

    /// <summary>
    /// Persisted progress could not be confirmed (store lacks inspection, inspection failed, or writer
    /// drain timed out while a storage operation may still be active).
    /// </summary>
    Unreconciled = 2
}
