namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// Closed, code-reviewed ELM/STN command descriptor. Internal constructor ensures arbitrary user text,
/// vehicle definitions, or external files can never construct or transmit unapproved commands.
/// </summary>
public sealed record ElmApprovedOperation
{
    internal ElmApprovedOperation(
        string operationId,
        string wireCommand,
        string displayName,
        byte? expectedService,
        byte? expectedParameterId,
        byte? expectedFrame,
        bool isAdapterConfig)
    {
        OperationId = operationId;
        WireCommand = wireCommand;
        DisplayName = displayName;
        ExpectedService = expectedService;
        ExpectedParameterId = expectedParameterId;
        ExpectedFrame = expectedFrame;
        IsAdapterConfig = isAdapterConfig;
    }

    public string OperationId { get; }
    public string WireCommand { get; }
    public string DisplayName { get; }
    public byte? ExpectedService { get; }
    public byte? ExpectedParameterId { get; }
    public byte? ExpectedFrame { get; }
    public bool IsAdapterConfig { get; }

    public override string ToString() => $"{DisplayName} ({WireCommand})";
}
