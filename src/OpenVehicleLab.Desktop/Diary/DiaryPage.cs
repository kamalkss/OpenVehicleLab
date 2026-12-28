using OpenVehicleLab.Core.Diagnostics.Diary;

namespace OpenVehicleLab.Desktop.Diary;

/// <summary>What the diary page shows.</summary>
/// <param name="Car">Null when no car is known.</param>
/// <param name="Cars">The cars to choose between, with the one that is shown.</param>
/// <param name="Cautions">Reasons why something is missing or will not work.</param>
/// <param name="CanWrite">False when the stored diary could not be read.</param>
/// <param name="Slots">The car labels that entries of this car carry.</param>
/// <param name="Slot">The label that is shown, or null for all of them.</param>
internal sealed record DiaryPage(DiaryCar? Car, IReadOnlyList<DiaryCar> Cars, CarDiary Diary, IReadOnlyList<string> Cautions, bool CanWrite,
    IReadOnlyList<string>? Slots = null, string? Slot = null);
