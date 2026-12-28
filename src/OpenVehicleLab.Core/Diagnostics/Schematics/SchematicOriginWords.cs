using OpenVehicleLab.Core.Diagnostics.CarFiles;

namespace OpenVehicleLab.Core.Diagnostics.Schematics;

/// <summary>How a value is made, in the few words that fit on a part.</summary>
internal static class SchematicOriginWords
{
    public static string For(string signalId, CarKnowledge knowledge) => signalId switch
    {
        "at.read_voltage" => "Measured by the adapter",
        _ when signalId.StartsWith("calc.", StringComparison.Ordinal) => "Calculated by this app",
        _ when signalId.StartsWith("obd.misfire_", StringComparison.Ordinal) => Words(DataOrigin.DiagnosticResult),
        _ => Words(knowledge.Sensor(signalId)?.Origin ?? DataOrigin.Unknown),
    };

    public static string Words(DataOrigin origin) => origin switch
    {
        DataOrigin.DirectPhysical => "Measured by a sensor",
        DataOrigin.EcuFiltered => "Measured, smoothed by the car",
        DataOrigin.Calculated => "Calculated by the car",
        DataOrigin.EstimatedModelled => "Estimated by the car",
        DataOrigin.Commanded => "Asked for by the car, not proof",
        DataOrigin.LearnedAdaptation => "Learned by the car",
        DataOrigin.StatusFlag => "Status flag",
        DataOrigin.DiagnosticResult => "Result of a test by the car",
        DataOrigin.Counter => "Counted by the car",
        DataOrigin.Identification => "Identification",
        _ => "Origin not stated",
    };
}
