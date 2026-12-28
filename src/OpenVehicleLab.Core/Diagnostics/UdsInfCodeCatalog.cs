namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// Plain words for the three-digit detail codes (INF) that Toyota and Lexus store with some fault codes. Only numbers that
/// a public page explains are listed; any other number is shown as it is. The words are this project's own, not checked
/// against the maker's repair information, and no car of this project has shown one of these.
/// </summary>
/// <remarks>
/// Read on 2026-12-28:
/// https://automotivetechinfo.com/2021/11/diagnosing-toyota-high-voltage-ground-isolation-faults/ (526, 611 to 614) and
/// https://greentecauto.com/error-code/p0aa6/ (526, 612, and 613 and 614 as other places of the high-voltage system).
/// </remarks>
public static class UdsInfCodeCatalog
{
    /// <param name="baseCode">The code without a failure type, such as P0AA6.</param>
    /// <param name="infCode">Three digits, such as 612.</param>
    /// <returns>Null when no words are known for this pair.</returns>
    public static string? Describe(string baseCode, string infCode) => (baseCode, infCode) switch
    {
        ("P0AA6", "526") => "High-voltage isolation fault detected (general)",
        ("P0AA6", "611") => "Isolation fault around the air conditioning compressor, its high-voltage cables or plug",
        ("P0AA6", "612") => "Isolation fault in the high-voltage battery area",
        ("P0AA6", "613") => "Isolation fault in the motor or generator windings, their cables or the inverter output",
        ("P0AA6", "614") => "Isolation fault in the inverter or the high-voltage cables from the battery to it",
        _ => null,
    };
}
