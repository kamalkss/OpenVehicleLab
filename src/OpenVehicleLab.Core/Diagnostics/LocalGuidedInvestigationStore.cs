using System.Globalization;
using System.Text.Json;
using OpenVehicleLab.Core.Diagnostics.CarFiles;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// Cross-process locked, bounded, atomic JSON persistence for guided diagnostic investigations,
/// keyed strictly by (FaultCode, ReportingEcu, SessionId, VehicleProfileId) to prevent cross-fault or cross-vehicle leaks.
/// </summary>
public sealed class LocalGuidedInvestigationStore
{
    public const int MaxRecords = 200;
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly AtomicLockedJsonFile _file;

    public LocalGuidedInvestigationStore(string? filePath = null, LocalJsonStoreOptions? options = null)
    {
        string resolvedPath = !string.IsNullOrWhiteSpace(filePath)
            ? Path.GetFullPath(filePath)
            : Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "OpenVehicleLab",
                "guided-investigations.json");

        _file = new AtomicLockedJsonFile(resolvedPath, options);
    }

    public string FilePath => _file.TargetPath;

    internal AtomicLockedJsonFile StorageFile => _file;

    public IReadOnlyList<GuidedInvestigationRecord> LoadAll() => LoadAll(CancellationToken.None);

    public IReadOnlyList<GuidedInvestigationRecord> LoadAll(CancellationToken cancellationToken) =>
        _file.Read(
            static () => new List<GuidedInvestigationRecord>(),
            ValidateRecords,
            JsonOptions,
            cancellationToken);

    public GuidedInvestigationRecord? FindMatch(
        string faultCode,
        string? reportingEcu,
        string? sessionId,
        string? vehicleProfileId) =>
        FindMatch(faultCode, reportingEcu, sessionId, vehicleProfileId, CancellationToken.None);

    public GuidedInvestigationRecord? FindMatch(
        string faultCode,
        string? reportingEcu,
        string? sessionId,
        string? vehicleProfileId,
        CancellationToken cancellationToken)
    {
        string codeKey = NormalizeKey(faultCode);
        string ecuKey = NormalizeKey(reportingEcu);
        string sessionKey = NormalizeKey(sessionId);
        string profileKey = NormalizeKey(vehicleProfileId);

        foreach (GuidedInvestigationRecord rec in LoadAll(cancellationToken))
        {
            if (KeysMatch(rec, codeKey, ecuKey, sessionKey, profileKey))
            {
                return rec;
            }
        }

        return null;
    }

    public GuidedInvestigationRecord Save(GuidedInvestigationRecord incoming) =>
        Save(incoming, CancellationToken.None);

    public GuidedInvestigationRecord Save(
        GuidedInvestigationRecord incoming,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(incoming);
        ArgumentException.ThrowIfNullOrWhiteSpace(incoming.FaultCode);

        string? incomingError = ValidateRecord(
            incoming with
            {
                FormatVersion = GuidedInvestigationRecord.SupportedFormatVersion,
                Revision = Math.Max(1, incoming.Revision),
                SavedUtc = string.IsNullOrWhiteSpace(incoming.SavedUtc)
                    ? "pending"
                    : incoming.SavedUtc,
            },
            0);
        if (!string.IsNullOrEmpty(incomingError))
        {
            throw new ArgumentException(incomingError, nameof(incoming));
        }

        string codeKey = NormalizeKey(incoming.FaultCode);
        string ecuKey = NormalizeKey(incoming.ReportingEcu);
        string sessionKey = NormalizeKey(incoming.SessionId);
        string profileKey = NormalizeKey(CarKnowledge.CurrentId(incoming.VehicleProfileId));

        GuidedInvestigationRecord? stamped = null;

        _file.Update(
            static () => new List<GuidedInvestigationRecord>(),
            all =>
            {
                GuidedInvestigationRecord? existing = all.FirstOrDefault(r =>
                    KeysMatch(r, codeKey, ecuKey, sessionKey, profileKey));
                int nextRevision = existing is null
                    ? Math.Max(1, incoming.Revision)
                    : checked(existing.Revision + 1);

                all.RemoveAll(r => KeysMatch(r, codeKey, ecuKey, sessionKey, profileKey));
                stamped = incoming with
                {
                    FormatVersion = GuidedInvestigationRecord.SupportedFormatVersion,
                    Revision = nextRevision,
                    SavedUtc = DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss 'UTC'", CultureInfo.InvariantCulture),
                };

                all.Insert(0, stamped);
                if (all.Count > MaxRecords)
                {
                    all.RemoveRange(MaxRecords, all.Count - MaxRecords);
                }

                return (all, true);
            },
            ValidateRecords,
            JsonOptions,
            cancellationToken);

        return stamped!;
    }

    private static bool KeysMatch(
        GuidedInvestigationRecord rec,
        string codeKey,
        string ecuKey,
        string sessionKey,
        string profileKey) =>
        string.Equals(NormalizeKey(rec.FaultCode), codeKey, StringComparison.OrdinalIgnoreCase)
        && string.Equals(NormalizeKey(rec.ReportingEcu), ecuKey, StringComparison.OrdinalIgnoreCase)
        && string.Equals(NormalizeKey(rec.SessionId), sessionKey, StringComparison.OrdinalIgnoreCase)
        && string.Equals(NormalizeKey(CarKnowledge.CurrentId(rec.VehicleProfileId)), profileKey, StringComparison.OrdinalIgnoreCase);

    private static string NormalizeKey(string? raw) => string.IsNullOrWhiteSpace(raw) ? "(none)" : raw.Trim();

    private static string? ValidateRecords(List<GuidedInvestigationRecord> records)
    {
        for (int i = 0; i < records.Count; i++)
        {
            string? error = ValidateRecord(records[i], i);
            if (!string.IsNullOrEmpty(error))
            {
                return error;
            }
        }

        return null;
    }

    private static string? ValidateRecord(GuidedInvestigationRecord? record, int index)
    {
        if (record is null)
        {
            return $"Guided investigation record at index {index} is null.";
        }

        if (!string.Equals(record.FormatVersion, GuidedInvestigationRecord.SupportedFormatVersion, StringComparison.Ordinal))
        {
            return $"Guided investigation record at index {index} has unsupported FormatVersion '{record.FormatVersion}'.";
        }

        if (string.IsNullOrWhiteSpace(record.FaultCode))
        {
            return $"Guided investigation record at index {index} has a missing or blank FaultCode.";
        }

        if (record.ReportingEcu is null
            || record.SessionId is null
            || record.VehicleProfileId is null
            || record.VehicleContextSummary is null
            || record.KnowledgeVersion is null
            || record.DefinitionVersion is null
            || record.ConclusionNote is null
            || record.SavedUtc is null)
        {
            return $"Guided investigation record '{record.FaultCode}' at index {index} is missing a required string field.";
        }

        if (record.LinkedAppendIndices is null || record.Hypotheses is null)
        {
            return $"Guided investigation record '{record.FaultCode}' at index {index} is missing required collections.";
        }

        if (record.Revision < 1)
        {
            return $"Guided investigation record '{record.FaultCode}' at index {index} has invalid Revision {record.Revision}.";
        }

        for (int j = 0; j < record.Hypotheses.Count; j++)
        {
            GuidedHypothesisResultEntry? hypothesis = record.Hypotheses[j];
            if (hypothesis is null)
            {
                return $"Guided investigation record '{record.FaultCode}' at index {index} contains a null hypothesis at index {j}.";
            }

            if (hypothesis.HypothesisId is null || hypothesis.Title is null || hypothesis.UserNote is null)
            {
                return $"Guided investigation record '{record.FaultCode}' at index {index} hypothesis {j} is missing a required string field.";
            }

            if (!Enum.IsDefined(hypothesis.Status))
            {
                return $"Guided investigation record '{record.FaultCode}' at index {index} hypothesis {j} has invalid Status '{hypothesis.Status}'.";
            }
        }

        if (record.RelatedSessionIds is not null)
        {
            foreach (string related in record.RelatedSessionIds)
            {
                if (related is null)
                {
                    return $"Guided investigation record '{record.FaultCode}' at index {index} contains a null RelatedSessionIds element.";
                }
            }
        }

        return null;
    }
}
