namespace OpenVehicleLab.Core.Diagnostics.HealthCheck;

/// <summary>A hint that a code of one module may follow from what is seen of another. The code stays listed.</summary>
public sealed record CrossEcuFaultLink(string ModuleId, string Code, string RelatedModuleId, string Hint);
