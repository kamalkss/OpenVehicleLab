namespace OpenVehicleLab.Core.Export;

/// <summary>One recorded loss or clock problem. <paramref name="KnownCount"/> is null when nobody knows how much is missing.</summary>
internal sealed record SavvyCanManifestQualityEvent(long AppendIndex, int ClockSegmentId, long Ticks, string Kind, string Stage, long? KnownCount);
