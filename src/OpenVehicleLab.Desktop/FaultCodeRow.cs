using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Desktop;

/// <summary>Tabular fault-code view item combining parsed DTC evidence, imported report context, freeze-frame link, and local knowledge.</summary>
public sealed record FaultCodeRow(
    ParsedDiagnosticTroubleCode Code,
    string DisplayCode,
    string NamespaceLabel,
    string StatusLabel,
    string SourceEcu,
    string FreezeFrameLabel,
    string KnowledgeTitle,
    string RawHex,
    DiagnosticKnowledgeEntry? Knowledge,
    DiagnosticFreezeFrameAssociation? FreezeFrame,
    ImportedDtcContext? ImportedContext = null,
    string RawAndStatusSummary = "-",
    string ServiceLabel = "-",
    string AppendIndexLabel = "-");
