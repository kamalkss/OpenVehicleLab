using System.Collections.Immutable;

namespace OpenVehicleLab.Core.Diagnostics.Enhanced;

/// <summary>
/// The modules whose fault codes may be read without a vehicle definition, for each make group (ADR 0007). No airbag
/// computer, camera or broadcast address is here, and a group that is not mapped gets engine and gearbox only. The
/// addresses are what is usual for the make. They are not checked on any car, so a module may simply not answer.
/// </summary>
public static class BrandSafeModuleCatalog
{
    private static readonly CatalogModule Engine = Module("Engine", "7E0", "7E8");
    private static readonly CatalogModule Gearbox = Module("Gearbox", "7E1", "7E9");
    private static readonly ImmutableArray<CatalogModule> Powertrain = [Engine, Gearbox];

    private static readonly ImmutableArray<CatalogModule> Toyota =
    [
        Engine,
        Gearbox,
        Module("Hybrid control", "7E2", "7EA"),
        Module("Hybrid battery", "7E3", "7EB"),
        Module("Brakes and stability control", "7B0", "7B8"),
        Module("Instrument cluster", "7C0", "7C8"),
        Module("Heating and air conditioning", "7C4", "7CC"),
        new("Tyre pressures", new EnhancedTarget("750", "758", 0x2A)),
    ];

    private static readonly ImmutableArray<CatalogModule> Honda =
    [
        Module("Engine", "18DA10F1", "18DAF110"),
        Module("Gearbox", "18DA18F1", "18DAF118"),
        Module("Brakes and stability control", "18DA28F1", "18DAF128"),
        Module("Power steering", "18DA30F1", "18DAF130"),
        Module("Instrument cluster", "18DA60F1", "18DAF160"),
    ];

    private static readonly ImmutableArray<CatalogModule> MazdaFord =
    [
        Engine,
        Gearbox,
        Module("Brakes and stability control", "760", "768"),
        Module("Instrument cluster", "720", "728"),
        Module("Power steering", "730", "738"),
        Module("Heating and air conditioning", "733", "73B"),
    ];

    private static readonly ImmutableArray<CatalogModule> Vag =
    [
        Engine,
        Gearbox,
        Module("Brakes and stability control", "713", "77D"),
        Module("Instrument cluster", "714", "77E"),
        Module("CAN gateway", "710", "77A"),
        Module("Power steering", "712", "77C"),
        Module("Heating and air conditioning", "746", "7B0"),
    ];

    public static ImmutableArray<CatalogModule> For(CarBrandFamily family) => family switch
    {
        CarBrandFamily.ToyotaLexus => Toyota,
        CarBrandFamily.HondaAcura => Honda,
        CarBrandFamily.MazdaFordEu => MazdaFord,
        CarBrandFamily.Vag => Vag,
        _ => Powertrain,
    };

    /// <summary>
    /// The reply address of a listed module that does not answer eight above the address it is asked on, or null.
    /// </summary>
    public static string? UnusualReply(string txCanId) => Vag
        .Select(static m => m.Target)
        .FirstOrDefault(t => t.TxCanId == txCanId && Convert.ToInt32(t.RxCanId, 16) != Convert.ToInt32(t.TxCanId, 16) + 8)?.RxCanId;

    private static CatalogModule Module(string name, string tx, string rx) => new(name, new EnhancedTarget(tx, rx));
}
