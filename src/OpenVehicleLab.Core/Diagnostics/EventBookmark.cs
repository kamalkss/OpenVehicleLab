namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>A marked moment as it is saved: what it was, and a short note if there is one.</summary>
public sealed record EventBookmark(EventBookmarkKind Kind, string? Note);
