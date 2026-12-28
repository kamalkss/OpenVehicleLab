using System.Globalization;
using OpenVehicleLab.Core.Diagnostics.CarFiles;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Desktop.Sessions;
using OpenVehicleLab.Storage.Sqlite;

namespace OpenVehicleLab.Desktop.Start;

/// <param name="Label">Null when the recording could not be read.</param>
internal sealed record NamedRecording(SessionReference Reference, string Name, RecordingLabel? Label)
{
    /// <summary>Invented values, a desk test or an imported file are never a reading of a car.</summary>
    public bool IsCarReading => Label?.Provenance is { Origin: EvidenceOrigin.Physical, AcquisitionMethod: not AcquisitionMethod.FileImport, ScenarioId: { } id }
        && id.StartsWith("car-", StringComparison.Ordinal);
}

/// <summary>Names for people instead of session IDs, such as "Lexus IS250, 24 Dec, 14:20".</summary>
internal static class RecordingNames
{
    public static string Name(Provenance provenance, DateTimeOffset created, DateTimeOffset now) => $"{What(provenance)}, {When(created, now)}";

    public static string When(DateTimeOffset created, DateTimeOffset now)
    {
        DateTimeOffset local = created.ToLocalTime();
        return local.ToString(local.Year == now.ToLocalTime().Year ? "d MMM, HH:mm" : "d MMM yyyy, HH:mm", CultureInfo.InvariantCulture);
    }

    private static string What(Provenance provenance) => provenance switch
    {
        { AcquisitionMethod: AcquisitionMethod.FileImport } => "Imported file",
        { Origin: EvidenceOrigin.Synthetic } => "Demo",
        { Origin: EvidenceOrigin.Physical, ScenarioId: { } id } when id.StartsWith("bench-pretend-", StringComparison.Ordinal) => "Desk test",
        { Origin: EvidenceOrigin.Physical, ScenarioId: { } id } when id.StartsWith("car-", StringComparison.Ordinal) =>
            CarKnowledge.FromScenario(id)?.Car is { } car ? $"{car.Manufacturer} {car.Model}" : "Car",
        _ => "Recording",
    };
}
