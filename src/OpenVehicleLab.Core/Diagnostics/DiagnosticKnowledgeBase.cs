using OpenVehicleLab.Core.Diagnostics.CarFiles;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// The general fault code explanations, from vehicle-profiles/common/faults.json. They are the same for every car, never
/// verified on one, and unknown or maker codes get no invented meaning. Use <see cref="CarKnowledge"/> when the car is known.
/// </summary>
public static class DiagnosticKnowledgeBase
{
    public static IReadOnlyCollection<DiagnosticKnowledgeEntry> All => CarKnowledge.General.Faults;

    public static DiagnosticKnowledgeEntry? Lookup(ParsedDiagnosticTroubleCode code)
    {
        ArgumentNullException.ThrowIfNull(code);
        return CarKnowledge.General.Lookup(code.BaseCode, code.Namespace);
    }

    public static FaultExplanation Explain(string code, DtcNamespace codeNamespace) => CarKnowledge.General.Explain(code, codeNamespace);
}
