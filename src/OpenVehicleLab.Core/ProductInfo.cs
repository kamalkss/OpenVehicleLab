namespace OpenVehicleLab.Core;

/// <summary>
/// Minimal immutable descriptor of the current OpenVehicleLab application build and scope.
/// </summary>
public sealed record ProductInfo
{
    public ProductInfo(string name, string summary, string stage, bool supportsPhysicalHardware)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("Product name must not be empty.", nameof(name));
        }

        if (string.IsNullOrWhiteSpace(summary))
        {
            throw new ArgumentException("Product summary must not be empty.", nameof(summary));
        }

        if (string.IsNullOrWhiteSpace(stage))
        {
            throw new ArgumentException("Product stage must not be empty.", nameof(stage));
        }

        Name = name;
        Summary = summary;
        Stage = stage;
        SupportsPhysicalHardware = supportsPhysicalHardware;
    }

    public string Name { get; }
    public string Summary { get; }
    public string Stage { get; }
    public bool SupportsPhysicalHardware { get; }
    public static ProductInfo Current { get; } =
        new(
            name: "OpenVehicleLab",
            summary: "Local-first automotive diagnostic evidence platform.",
            stage: "Software foundation (offline only; no vehicle or hardware access).",
            supportsPhysicalHardware: false
        );
}
