using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Desktop;

/// <summary>Editable row model binding a guided investigation hypothesis to the WPF DataGrid.</summary>
public sealed class GuidedHypothesisGridRow
{
    public static InvestigationHypothesisStatus[] StatusOptions { get; } = Enum.GetValues<InvestigationHypothesisStatus>();

    public required string HypothesisId { get; init; }
    public required string Title { get; init; }
    public required string Mechanism { get; init; }
    public required string EvidenceSummary { get; init; }
    public required string ExternalTests { get; init; }
    public InvestigationHypothesisStatus Status { get; set; }
    public string UserNote { get; set; } = string.Empty;
}
