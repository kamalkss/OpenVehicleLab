using System.Collections.Immutable;
using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Desktop.Findings;

/// <summary>Finds which readings can be opened in the Evidence tab: only saved records of the recording that is open.</summary>
internal static class EvidenceLinks
{
    public static ImmutableArray<long> InSession(ImmutableArray<DiagnosticEvidenceReference> references, string? sessionId) =>
        [.. (references.IsDefault ? [] : references)
            .Where(r => r.IsPersisted && string.Equals(r.SessionId, sessionId, StringComparison.Ordinal))
            .Select(static r => r.AppendIndex!.Value)
            .Distinct()
            .Order()];
}
