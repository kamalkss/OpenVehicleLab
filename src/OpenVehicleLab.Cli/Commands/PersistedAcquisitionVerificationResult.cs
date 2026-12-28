namespace OpenVehicleLab.Cli.Commands;

internal sealed record PersistedAcquisitionVerificationResult(
    bool IsValid,
    PersistedAcquisitionFailureCategory Category,
    string? Detail)
{
    public static PersistedAcquisitionVerificationResult Success { get; } =
        new(true, PersistedAcquisitionFailureCategory.None, null);

    public static PersistedAcquisitionVerificationResult Failure(
        PersistedAcquisitionFailureCategory category,
        string detail) =>
        new(false, category, detail);
}
