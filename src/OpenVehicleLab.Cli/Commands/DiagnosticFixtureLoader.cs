using System.Text;
using System.Text.Json;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Evidence;

namespace OpenVehicleLab.Cli.Commands;

/// <summary>
/// Bounded, untrusted-input fixture loader enforcing actual byte-stream limits, JSON depth limits,
/// collection caps, text-length caps, and overflow-safe numeric range checks.
/// </summary>
internal static class DiagnosticFixtureLoader
{
    public const int MaxFixtureBytes = 1024 * 1024;
    public const int MaxJsonDepth = 16;
    public const int MaxHexLength = 8192;
    public const int MaxTextLength = 512;

    public static bool TryLoadCase(
        string fixturePath,
        string? caseId,
        List<DiagnosticResponseEnvelope> responses,
        List<string> manualDtcs,
        out string? selectedCaseLabel,
        out EvidenceOrigin origin,
        out string? error)
    {
        ArgumentNullException.ThrowIfNull(responses);
        ArgumentNullException.ThrowIfNull(manualDtcs);
        selectedCaseLabel = null;
        origin = EvidenceOrigin.Unknown;

        if (!File.Exists(fixturePath))
        {
            error = $"Fixture file not found: '{fixturePath}'.";
            return false;
        }

        try
        {
            byte[] rawUtf8 = ReadBoundedBytes(fixturePath, MaxFixtureBytes);
            var options = new JsonDocumentOptions
            {
                MaxDepth = MaxJsonDepth,
                CommentHandling = JsonCommentHandling.Disallow,
                AllowTrailingCommas = false,
            };

            using JsonDocument doc = JsonDocument.Parse(rawUtf8, options);
            if (doc.RootElement.ValueKind != JsonValueKind.Object
                || !doc.RootElement.TryGetProperty("cases", out JsonElement cases)
                || cases.ValueKind != JsonValueKind.Array)
            {
                error = $"Fixture '{fixturePath}' must be a JSON object containing a 'cases' array.";
                return false;
            }

            if (!TryReadOptionalString(doc.RootElement, "fixture_id", MaxTextLength, out string? fixtureId, out string? fixtureIdError))
            {
                error = fixtureIdError;
                return false;
            }

            // Only a file that names itself synthetic may use the demonstration rules. Any other file could hold real readings.
            if (fixtureId?.StartsWith("ovl.synthetic.", StringComparison.Ordinal) == true)
            {
                origin = EvidenceOrigin.Synthetic;
            }

            JsonElement? chosen = null;
            foreach (JsonElement item in cases.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                {
                    error = "Fixture case entry must be a JSON object.";
                    return false;
                }

                if (!TryReadOptionalString(item, "id", MaxTextLength, out string? id, out string? idErr))
                {
                    error = idErr;
                    return false;
                }

                if (caseId is null || string.Equals(id, caseId, StringComparison.Ordinal))
                {
                    chosen = item;
                    selectedCaseLabel = id;
                    break;
                }
            }

            if (chosen is null)
            {
                error = $"Fixture case '{caseId}' was not found in '{fixturePath}'.";
                return false;
            }

            JsonElement caseEl = chosen.Value;
            if (caseEl.TryGetProperty("manual_dtcs", out JsonElement manualEl))
            {
                if (manualEl.ValueKind != JsonValueKind.Array)
                {
                    error = "'manual_dtcs' must be a JSON array.";
                    return false;
                }

                foreach (JsonElement dtcEl in manualEl.EnumerateArray())
                {
                    if (dtcEl.ValueKind != JsonValueKind.String)
                    {
                        error = "Each manual DTC entry must be a JSON string.";
                        return false;
                    }

                    if (manualDtcs.Count >= OfflineDiagnosticInvestigator.MaxManualDtcs)
                    {
                        error = $"Manual DTC count exceeds bounded limit ({OfflineDiagnosticInvestigator.MaxManualDtcs}).";
                        return false;
                    }

                    string? code = dtcEl.GetString();
                    if (string.IsNullOrWhiteSpace(code) || code.Length > 32)
                    {
                        error = "Manual DTC string is empty or exceeds maximum length.";
                        return false;
                    }

                    manualDtcs.Add(code);
                }
            }

            if (caseEl.TryGetProperty("responses", out JsonElement respEl))
            {
                if (respEl.ValueKind != JsonValueKind.Array)
                {
                    error = "'responses' must be a JSON array.";
                    return false;
                }

                foreach (JsonElement r in respEl.EnumerateArray())
                {
                    if (r.ValueKind != JsonValueKind.Object)
                    {
                        error = "Each response entry must be a JSON object.";
                        return false;
                    }

                    if (responses.Count >= OfflineDiagnosticInvestigator.MaxResponseEnvelopes)
                    {
                        error = $"Response envelope count exceeds bounded limit ({OfflineDiagnosticInvestigator.MaxResponseEnvelopes}).";
                        return false;
                    }

                    if (!TryReadOptionalString(r, "source_ecu", MaxTextLength, out string? ecu, out string? ecuErr))
                    {
                        error = ecuErr;
                        return false;
                    }

                    if (!TryReadRequiredByte(r, "service_id", out byte sid, out string? sidErr))
                    {
                        error = sidErr;
                        return false;
                    }

                    if (!TryReadOptionalByte(r, "expected_pid", out byte? expectedPid, out string? pidErr)
                        || !TryReadOptionalByte(r, "expected_frame", out byte? expectedFrame, out pidErr))
                    {
                        error = pidErr;
                        return false;
                    }

                    if (!TryReadOptionalString(r, "payload_kind", MaxTextLength, out string? payloadKindText, out string? kindErr))
                    {
                        error = kindErr;
                        return false;
                    }

                    ObdRawPayloadKind payloadKind = ObdRawPayloadKind.CompleteApplicationPayload;
                    if (!string.IsNullOrWhiteSpace(payloadKindText)
                        && !Enum.TryParse(payloadKindText, ignoreCase: false, out payloadKind))
                    {
                        error = $"Unknown payload_kind '{payloadKindText}'.";
                        return false;
                    }

                    if (!TryReadOptionalString(r, "raw_hex", MaxHexLength, out string? hex, out string? hexErr))
                    {
                        error = hexErr;
                        return false;
                    }

                    if (payloadKind == ObdRawPayloadKind.CompleteApplicationPayload && hex is null)
                    {
                        error = "Response entry is missing 'raw_hex'.";
                        return false;
                    }

                    if (!TryReadOptionalString(r, "note", MaxTextLength, out string? note, out string? noteErr))
                    {
                        error = noteErr;
                        return false;
                    }

                    responses.Add(new DiagnosticResponseEnvelope(
                        ecu,
                        sid,
                        hex ?? string.Empty,
                        expectedPid,
                        note,
                        expectedFrame,
                        payloadKind));
                }
            }

            error = null;
            return true;
        }
        catch (Exception ex) when (ex is JsonException or IOException or InvalidOperationException or FormatException or InvalidDataException)
        {
            error = $"Failed to load diagnostic fixture '{fixturePath}': {ex.Message}";
            return false;
        }
    }

    private static byte[] ReadBoundedBytes(string path, int maxBytes)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var ms = new MemoryStream();
        byte[] buffer = new byte[8192];
        int totalRead = 0;
        while (true)
        {
            int read = fs.Read(buffer, 0, buffer.Length);
            if (read == 0)
            {
                break;
            }

            totalRead = checked(totalRead + read);
            if (totalRead > maxBytes)
            {
                throw new InvalidDataException($"Fixture file exceeds maximum bounded read size ({maxBytes} bytes).");
            }

            ms.Write(buffer, 0, read);
        }

        return ms.ToArray();
    }

    private static bool TryReadOptionalString(
        JsonElement obj,
        string propertyName,
        int maxLength,
        out string? value,
        out string? error)
    {
        value = null;
        if (!obj.TryGetProperty(propertyName, out JsonElement prop) || prop.ValueKind == JsonValueKind.Null)
        {
            error = null;
            return true;
        }

        if (prop.ValueKind != JsonValueKind.String)
        {
            error = $"Property '{propertyName}' must be a JSON string.";
            return false;
        }

        string text = prop.GetString() ?? string.Empty;
        if (text.Length > maxLength)
        {
            error = $"Property '{propertyName}' length ({text.Length}) exceeds maximum ({maxLength}).";
            return false;
        }

        value = text;
        error = null;
        return true;
    }

    private static bool TryReadRequiredByte(JsonElement obj, string propertyName, out byte value, out string? error)
    {
        value = 0;
        if (!obj.TryGetProperty(propertyName, out JsonElement prop) || prop.ValueKind != JsonValueKind.Number)
        {
            error = $"Property '{propertyName}' must be an integer in [0..255].";
            return false;
        }

        if (!prop.TryGetInt64(out long raw) || raw is < 0 or > 255)
        {
            error = $"Property '{propertyName}' value is out of range [0..255].";
            return false;
        }

        value = (byte)raw;
        error = null;
        return true;
    }

    private static bool TryReadOptionalByte(JsonElement obj, string propertyName, out byte? value, out string? error)
    {
        value = null;
        if (!obj.TryGetProperty(propertyName, out JsonElement prop) || prop.ValueKind == JsonValueKind.Null)
        {
            error = null;
            return true;
        }

        if (prop.ValueKind != JsonValueKind.Number || !prop.TryGetInt64(out long raw) || raw is < 0 or > 255)
        {
            error = $"Property '{propertyName}' must be an integer in [0..255] when present.";
            return false;
        }

        value = (byte)raw;
        error = null;
        return true;
    }
}
