namespace OpenVehicleLab.Core.Diagnostics.Diary;

/// <summary>A saved reading of the car.</summary>
/// <param name="Name">For people, such as "Lexus IS250, 24 Dec, 14:20".</param>
/// <param name="Recorded">In local time.</param>
public sealed record DiaryReading(string Name, DateTime Recorded, string SessionId, string Folder);
