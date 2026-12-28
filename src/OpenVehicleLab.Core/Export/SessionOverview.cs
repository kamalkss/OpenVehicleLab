namespace OpenVehicleLab.Core.Export;

/// <summary>The few lines a person wants first after a reading. It follows the privacy rule of the share-safe summary.</summary>
/// <param name="Faults">One line for each fault code.</param>
/// <param name="FaultsNotRead">Each kind of fault code that was not, or not fully, read. Empty codes prove nothing for these.</param>
public sealed record SessionOverview(
    IReadOnlyList<string> Faults, IReadOnlyList<string> FaultsNotRead, int SensorsWithValue, int SensorsWithoutValue)
{
    /// <summary>Asks to confirm the car choice when the modules clearly disagree with it.</summary>
    public string? CarNote { get; init; }
}
