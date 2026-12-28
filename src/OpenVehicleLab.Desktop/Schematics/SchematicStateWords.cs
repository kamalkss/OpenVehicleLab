using OpenVehicleLab.Core.Diagnostics.Schematics;

namespace OpenVehicleLab.Desktop.Schematics;

/// <summary>The words and theme colours of a state. The word is always shown, so colour is never the only sign.</summary>
internal static class SchematicStateWords
{
    public static string Label(SchematicNodeState state) => state switch
    {
        SchematicNodeState.Fault => "Fault / Finding",
        SchematicNodeState.Borderline => "Borderline",
        SchematicNodeState.Observed => "Observed (no finding)",
        SchematicNodeState.MissingOrInvalid => "Missing / Invalid",
        _ => "Not read",
    };

    /// <summary>Keys of the theme's brushes: the card and its edge.</summary>
    public static (string Fill, string Line) Brushes(SchematicNodeState state) => state switch
    {
        SchematicNodeState.Fault => ("FaultSoft", "Fault"),
        SchematicNodeState.Borderline => ("CautionSoft", "Caution"),
        SchematicNodeState.Observed => ("GoodSoft", "GoodLine"),
        SchematicNodeState.MissingOrInvalid => ("SurfaceElevated", "StateMissing"),
        _ => ("Surface", "Line"),
    };
}
