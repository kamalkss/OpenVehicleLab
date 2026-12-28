using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using OpenVehicleLab.Core.Evidence;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// Bounded JSON loader and structural/numeric validator for local vehicle-specific read-only definition packs (ovl.vehicle-def.v1 and v2).
/// Never treats file-load success as proof of vehicle applicability.
/// </summary>
public static class VehicleDefinitionLoader
{
    public const int MaxJsonBytes = 256 * 1024;
    public const int MaxSignals = 128;
    public const int MaxExamplesPerSignal = 16;

    private static readonly JsonDocumentOptions JsonOptions = new()
    {
        AllowTrailingCommas = false,
        CommentHandling = JsonCommentHandling.Disallow,
        MaxDepth = 16,
    };

    private static readonly FrozenSet<string> SupportedUnits = FrozenSet.ToFrozenSet(
        [
            "rpm", "degC", "degF", "kPa", "psi", "bar", "pct", "%", "g/s", "mg/str",
            "deg", "deg/s", "km/h", "km", "mph", "V", "mV", "A", "mA", "ms", "s",
            "lambda", "ratio", "count", "bool", "state",
        ],
        StringComparer.OrdinalIgnoreCase);

    public static VehicleDefinitionValidationResult LoadFromFile(
        string filePath,
        VehicleApplicabilityProfile? profile = null,
        bool independentlyVerified = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        string fullPath = Path.GetFullPath(filePath);
        if (!File.Exists(fullPath))
        {
            return InvalidResult($"Vehicle definition file not found: '{fullPath}'.");
        }

        var fileInfo = new FileInfo(fullPath);
        if (fileInfo.Length > MaxJsonBytes)
        {
            return InvalidResult($"Vehicle definition file exceeds maximum bounded size ({fileInfo.Length} > {MaxJsonBytes} bytes).");
        }

        string json = File.ReadAllText(fullPath);
        return LoadFromJson(json, profile, independentlyVerified);
    }

    public static VehicleDefinitionValidationResult LoadFromJson(
        string json,
        VehicleApplicabilityProfile? profile = null,
        bool independentlyVerified = false)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return InvalidResult("Vehicle definition JSON is empty.");
        }

        if (System.Text.Encoding.UTF8.GetByteCount(json) > MaxJsonBytes)
        {
            return InvalidResult($"Vehicle definition JSON exceeds {MaxJsonBytes} UTF-8 byte limit.");
        }

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(json, JsonOptions);
        }
        catch (JsonException ex)
        {
            return InvalidResult($"Invalid vehicle definition JSON: {ex.Message}");
        }

        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return InvalidResult("Vehicle definition JSON root must be an object.");
            }

            return ParseAndValidateObject(doc.RootElement, profile, independentlyVerified);
        }
    }

    public static VehicleDefinitionValidationResult ValidatePack(
        VehicleDefinitionPack pack,
        VehicleApplicabilityProfile? profile = null,
        bool independentlyVerified = false)
    {
        ArgumentNullException.ThrowIfNull(pack);
        var errors = new List<string>();
        var warnings = new List<string>();

        ValidatePackCore(pack, errors, warnings);
        if (errors.Count > 0)
        {
            return new VehicleDefinitionValidationResult(
                IsValid: false,
                VehicleDefinitionApplicabilityStatus.InvalidDefinition,
                $"Definition '{pack.DefinitionId}' failed validation with {errors.Count} error(s).",
                [.. errors],
                [.. warnings],
                Pack: null);
        }

        return VehicleDefinitionEvaluator.EvaluateValidatedPack(pack, profile, warnings, independentlyVerified);
    }

    private static VehicleDefinitionValidationResult ParseAndValidateObject(
        JsonElement root,
        VehicleApplicabilityProfile? profile,
        bool independentlyVerified)
    {
        var errors = new List<string>();
        var warnings = new List<string>();

        string formatVersion = ReadRequiredString(root, "formatVersion", errors);
        string definitionId = ReadRequiredString(root, "definitionId", errors);
        string definitionVersion = ReadRequiredString(root, "definitionVersion", errors);
        string? manufacturer = ReadOptionalString(root, "manufacturer");
        string? model = ReadOptionalString(root, "model");
        string? generation = ReadOptionalString(root, "generation");
        int? modelYearMin = ReadOptionalInt(root, "modelYearMin", errors);
        int? modelYearMax = ReadOptionalInt(root, "modelYearMax", errors);
        string? market = ReadOptionalString(root, "market");
        string? engine = ReadOptionalString(root, "engine");
        string? ecuIdentity = ReadOptionalString(root, "ecuIdentity");
        string? calibration = ReadOptionalString(root, "calibrationRestriction");
        string? protocol = ReadOptionalString(root, "diagnosticProtocol");
        string? licenseNotice = ReadOptionalString(root, "licenseNotice");

        VehicleDefinitionVerificationStatus verificationStatus = ReadVerificationStatus(
            root,
            "verificationStatus",
            VehicleDefinitionVerificationStatus.Candidate,
            errors);

        ImmutableArray<VehicleSignalDefinition> signals = ParseSignals(root, errors);
        if (errors.Count > 0)
        {
            return new VehicleDefinitionValidationResult(
                IsValid: false,
                VehicleDefinitionApplicabilityStatus.InvalidDefinition,
                $"Definition JSON failed structural parsing with {errors.Count} error(s).",
                [.. errors],
                [.. warnings],
                Pack: null);
        }

        var pack = new VehicleDefinitionPack(
            formatVersion,
            definitionId,
            definitionVersion,
            manufacturer,
            model,
            generation,
            modelYearMin,
            modelYearMax,
            market,
            engine,
            ecuIdentity,
            calibration,
            protocol,
            verificationStatus,
            licenseNotice,
            signals);

        ValidatePackCore(pack, errors, warnings);
        if (errors.Count > 0)
        {
            return new VehicleDefinitionValidationResult(
                IsValid: false,
                VehicleDefinitionApplicabilityStatus.InvalidDefinition,
                $"Definition '{pack.DefinitionId}' failed validation with {errors.Count} error(s).",
                [.. errors],
                [.. warnings],
                Pack: null);
        }

        return VehicleDefinitionEvaluator.EvaluateValidatedPack(pack, profile, warnings, independentlyVerified);
    }

    private static ImmutableArray<VehicleSignalDefinition> ParseSignals(JsonElement root, List<string> errors)
    {
        if (!root.TryGetProperty("signals", out JsonElement signalsEl) || signalsEl.ValueKind != JsonValueKind.Array)
        {
            errors.Add("Missing required 'signals' array.");
            return [];
        }

        int count = signalsEl.GetArrayLength();
        if (count == 0)
        {
            errors.Add("Definition 'signals' array cannot be empty.");
            return [];
        }

        if (count > MaxSignals)
        {
            errors.Add($"Definition 'signals' count ({count}) exceeds limit ({MaxSignals}).");
            return [];
        }

        var builder = ImmutableArray.CreateBuilder<VehicleSignalDefinition>(count);
        int idx = 0;
        foreach (JsonElement sEl in signalsEl.EnumerateArray())
        {
            idx++;
            if (sEl.ValueKind != JsonValueKind.Object)
            {
                errors.Add($"signals[{idx - 1}] must be an object.");
                continue;
            }

            string signalId = ReadRequiredString(sEl, "signalId", errors, $"signals[{idx - 1}]");
            string displayName = ReadRequiredString(sEl, "displayName", errors, $"signals[{idx - 1}]");
            string vehicleSystem = ReadRequiredString(sEl, "vehicleSystem", errors, $"signals[{idx - 1}]");
            byte serviceId = ReadByteOrHex(sEl, "serviceId", errors, $"signals[{idx - 1}]");
            ushort did = ReadUInt16OrHex(sEl, "dataIdentifier", errors, $"signals[{idx - 1}]");
            int expectedMinBytes = ReadRequiredInt(sEl, "expectedMinPayloadBytes", errors, $"signals[{idx - 1}]");
            int byteOffset = ReadRequiredInt(sEl, "byteOffset", errors, $"signals[{idx - 1}]");
            int byteLength = ReadRequiredInt(sEl, "byteLength", errors, $"signals[{idx - 1}]");
            int? bitOffset = ReadOptionalInt(sEl, "bitOffset", errors);
            int? bitLength = ReadOptionalInt(sEl, "bitLength", errors);
            bool isSigned = ReadRequiredBool(sEl, "isSigned", errors, $"signals[{idx - 1}]");
            VehicleSignalByteOrder byteOrder = ReadByteOrder(sEl, "byteOrder", errors, $"signals[{idx - 1}]");
            decimal scale = ReadRequiredDecimal(sEl, "scale", errors, $"signals[{idx - 1}]");
            decimal offset = ReadRequiredDecimal(sEl, "offset", errors, $"signals[{idx - 1}]");
            string unit = ReadRequiredString(sEl, "unit", errors, $"signals[{idx - 1}]");
            string sourceRef = ReadRequiredString(sEl, "sourceReference", errors, $"signals[{idx - 1}]");
            VehicleDefinitionVerificationStatus sigVerif = ReadVerificationStatus(
                sEl,
                "verificationStatus",
                VehicleDefinitionVerificationStatus.Candidate,
                errors);
            ImmutableArray<VehicleSignalExample> examples = ParseExamples(sEl, errors, $"signals[{idx - 1}]");

            builder.Add(new VehicleSignalDefinition(
                signalId,
                displayName,
                vehicleSystem,
                serviceId,
                did,
                expectedMinBytes,
                byteOffset,
                byteLength,
                bitOffset,
                bitLength,
                isSigned,
                byteOrder,
                scale,
                offset,
                unit,
                sourceRef,
                sigVerif,
                examples)
            {
                Level = ReadOptionalInt(sEl, "level", errors),
                DataLength = ReadOptionalInt(sEl, "dataLength", errors),
                TxCanId = ReadOptionalString(sEl, "txCanId")?.ToUpperInvariant(),
                RxCanId = ReadOptionalString(sEl, "rxCanId")?.ToUpperInvariant(),
                ExtendedAddress = ReadOptionalHexByte(sEl, "extendedAddress", errors),
                TesterAddress = ReadOptionalHexByte(sEl, "testerAddress", errors),
                VerificationState = ReadVerificationState(sEl, errors),
                SourceTier = ReadOptionalInt(sEl, "sourceTier", errors),
                LicenseNotice = ReadOptionalString(sEl, "licenseNotice"),
                DualAnchorReferenceSignal = ReadOptionalString(sEl, "dualAnchorReferenceSignal"),
            });
        }

        return builder.ToImmutable();
    }

    private static ImmutableArray<VehicleSignalExample> ParseExamples(JsonElement signalEl, List<string> errors, string ctx)
    {
        if (!signalEl.TryGetProperty("expectedExamples", out JsonElement exEl))
        {
            return [];
        }

        if (exEl.ValueKind != JsonValueKind.Array)
        {
            errors.Add($"{ctx}.expectedExamples must be an array.");
            return [];
        }

        if (exEl.GetArrayLength() > MaxExamplesPerSignal)
        {
            errors.Add($"{ctx}.expectedExamples exceeds limit ({MaxExamplesPerSignal}).");
            return [];
        }

        var builder = ImmutableArray.CreateBuilder<VehicleSignalExample>();
        foreach (JsonElement item in exEl.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                errors.Add($"{ctx}.expectedExamples item must be an object.");
                continue;
            }

            string hex = ReadRequiredString(item, "responseHex", errors, ctx);
            decimal expected = ReadRequiredDecimal(item, "expectedValue", errors, ctx);
            string? note = ReadOptionalString(item, "note");
            builder.Add(new VehicleSignalExample(hex, expected, note));
        }

        return builder.ToImmutable();
    }

    private static void ValidatePackCore(VehicleDefinitionPack pack, List<string> errors, List<string> warnings)
    {
        if (pack.FormatVersion is not (VehicleDefinitionPack.SupportedFormatVersion or VehicleDefinitionPack.FormatVersion2))
        {
            errors.Add($"Unsupported definition formatVersion '{pack.FormatVersion}'; expected '{VehicleDefinitionPack.SupportedFormatVersion}' or '{VehicleDefinitionPack.FormatVersion2}'.");
        }

        if (string.IsNullOrWhiteSpace(pack.DefinitionId))
        {
            errors.Add("Missing required definitionId.");
        }
        else
        {
            try
            {
                _ = DomainValidation.ValidateIdentifier(pack.DefinitionId, nameof(pack.DefinitionId));
            }
            catch (ArgumentException ex)
            {
                errors.Add($"Invalid definitionId '{pack.DefinitionId}': {ex.Message}");
            }
        }

        if (string.IsNullOrWhiteSpace(pack.DefinitionVersion))
        {
            errors.Add("Missing required definitionVersion.");
        }

        if (pack.ModelYearMin.HasValue && (pack.ModelYearMin < 1980 || pack.ModelYearMin > 2100))
        {
            errors.Add($"Invalid modelYearMin {pack.ModelYearMin.Value}; expected 1980..2100.");
        }

        if (pack.ModelYearMax.HasValue && (pack.ModelYearMax < 1980 || pack.ModelYearMax > 2100))
        {
            errors.Add($"Invalid modelYearMax {pack.ModelYearMax.Value}; expected 1980..2100.");
        }

        if (pack.ModelYearMin.HasValue && pack.ModelYearMax.HasValue && pack.ModelYearMin.Value > pack.ModelYearMax.Value)
        {
            errors.Add($"modelYearMin ({pack.ModelYearMin.Value}) exceeds modelYearMax ({pack.ModelYearMax.Value}).");
        }

        if (pack.Signals.IsDefaultOrEmpty)
        {
            errors.Add("Vehicle definition pack must declare at least one signal.");
            return;
        }

        if (pack.Signals.Length > MaxSignals)
        {
            errors.Add($"Signal count ({pack.Signals.Length}) exceeds limit ({MaxSignals}).");
        }

        if (!pack.Signals.IsDefaultOrEmpty && string.IsNullOrWhiteSpace(pack.LicenseNotice))
        {
            errors.Add("A definition with maker-specific reads requires licenseNotice, the licence of its source.");
        }

        var seenSignalIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var byDid = new Dictionary<(byte ServiceId, ushort Did, string? Module), List<VehicleSignalDefinition>>();

        foreach (VehicleSignalDefinition sig in pack.Signals)
        {
            ValidateSingleSignal(sig, seenSignalIds, errors, warnings);

            var key = (sig.ServiceId, sig.DataIdentifier, sig.Module);
            if (!byDid.TryGetValue(key, out List<VehicleSignalDefinition>? sameDid))
            {
                sameDid = [];
                byDid[key] = sameDid;
            }

            foreach (VehicleSignalDefinition existing in sameDid)
            {
                if (RangesOverlap(existing, sig))
                {
                    errors.Add(
                        $"Conflicting signal definitions '{existing.SignalId}' and '{sig.SignalId}' share Service 0x{sig.ServiceId:X2} DID 0x{sig.DataIdentifier:X4} with overlapping byte/bit placement.");
                }
            }

            if (sig.DataLength is not null && sameDid.Any(s => s.DataLength is not null && s.DataLength != sig.DataLength))
            {
                errors.Add($"Signals on identifier 0x{sig.DataIdentifier:X4} give different dataLength values.");
            }

            sameDid.Add(sig);
        }
    }

    private static void ValidateAddress(VehicleSignalDefinition sig, List<string> errors)
    {
        if (sig.TxCanId is null && sig.RxCanId is null && sig.ExtendedAddress is null && sig.TesterAddress is null)
        {
            return;
        }

        if (sig.Target is not { } target)
        {
            errors.Add($"Signal '{sig.SignalId}' needs both txCanId and rxCanId.");
        }
        else if (EnhancedReadGuard.AddressProblem(target) is { } problem)
        {
            errors.Add($"Signal '{sig.SignalId}': {problem}");
        }
        else if (target.TxCanId.Length == 8
            ? !target.TxCanId.EndsWith((sig.TesterAddress ?? 0xF1).ToString("X2", CultureInfo.InvariantCulture), StringComparison.Ordinal)
            : sig.TesterAddress is not null)
        {
            errors.Add($"Signal '{sig.SignalId}' testerAddress does not agree with its txCanId.");
        }
    }

    private static SignalVerificationState? ReadVerificationState(JsonElement signal, List<string> errors)
    {
        if (ReadOptionalString(signal, "verificationState") is not { } text)
        {
            return null;
        }

        // By name only: a number would pass Enum.TryParse.
        foreach (SignalVerificationState state in Enum.GetValues<SignalVerificationState>())
        {
            if (string.Equals(state.ToString(), text, StringComparison.Ordinal))
            {
                return state;
            }
        }

        errors.Add($"Unknown verificationState '{text}'.");
        return null;
    }

    private static byte? ReadOptionalHexByte(JsonElement parent, string name, List<string> errors)
    {
        if (ReadOptionalString(parent, name) is not { } text)
        {
            return null;
        }

        if (text.Length == 2 && byte.TryParse(text, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out byte value))
        {
            return value;
        }

        errors.Add($"'{name}' must be two hex digits.");
        return null;
    }

    private static void ValidateSingleSignal(
        VehicleSignalDefinition sig,
        HashSet<string> seenSignalIds,
        List<string> errors,
        List<string> warnings)
    {
        if (string.IsNullOrWhiteSpace(sig.SignalId))
        {
            errors.Add("Signal missing signalId.");
            return;
        }

        try
        {
            _ = DomainValidation.ValidateIdentifier(sig.SignalId, nameof(sig.SignalId));
        }
        catch (ArgumentException ex)
        {
            errors.Add($"Invalid signalId '{sig.SignalId}': {ex.Message}");
        }

        if (!seenSignalIds.Add(sig.SignalId))
        {
            errors.Add($"Duplicate signalId '{sig.SignalId}' within vehicle definition pack.");
        }

        if (sig.ServiceId is not (0x19 or 0x21 or 0x22))
        {
            errors.Add($"Signal '{sig.SignalId}' specifies unsupported serviceId 0x{sig.ServiceId:X2}; only the reads 0x19, 0x21 and 0x22 are supported.");
        }

        if (sig.ServiceId == 0x22 && EnhancedReadGuard.IsVehicleNumber(sig.DataIdentifier))
        {
            errors.Add($"Signal '{sig.SignalId}' names the vehicle number, which is never read.");
        }

        ValidateAddress(sig, errors);

        // A 0x19 signal is a field of an extended data record; its identifier is the record number.
        if (sig.ServiceId == 0x19 && sig.DataIdentifier > 0xFF)
        {
            errors.Add($"Signal '{sig.SignalId}' uses 0x19, whose record number is one byte.");
        }

        if (sig.DataLength is { } length && (length < sig.ExpectedMinPayloadBytes || length > 4092))
        {
            errors.Add($"Signal '{sig.SignalId}' dataLength ({length}) must be from expectedMinPayloadBytes to 4092.");
        }

        if (sig.ServiceId == 0x21 && sig.DataIdentifier > 0xFF)
        {
            errors.Add($"Signal '{sig.SignalId}' uses 0x21, whose identifier is one byte.");
        }

        if (sig.Level is not (>= 0 and <= 3))
        {
            errors.Add($"Signal '{sig.SignalId}' needs a level from 0 to 3.");
        }

        if (sig.Level >= 2 && EnhancedReadGuard.IsUnproven(sig.VerificationState))
        {
            errors.Add($"Signal '{sig.SignalId}' is {sig.VerificationState} and so cannot claim level {sig.Level}.");
        }

        if (sig.SourceTier is not (null or (>= 1 and <= 9)))
        {
            errors.Add($"Signal '{sig.SignalId}' sourceTier must be from 1 to 9.");
        }

        if (sig.ExpectedMinPayloadBytes is < 1 or > 4092)
        {
            errors.Add($"Signal '{sig.SignalId}' expectedMinPayloadBytes ({sig.ExpectedMinPayloadBytes}) must be in [1, 4092].");
        }

        if (sig.ByteLength is not (1 or 2 or 4))
        {
            errors.Add($"Signal '{sig.SignalId}' byteLength ({sig.ByteLength}) must be 1, 2, or 4.");
        }

        if (sig.ByteOffset < 0 || sig.ByteOffset + sig.ByteLength > sig.ExpectedMinPayloadBytes)
        {
            errors.Add($"Signal '{sig.SignalId}' byte range [{sig.ByteOffset}..{sig.ByteOffset + sig.ByteLength}) exceeds expectedMinPayloadBytes ({sig.ExpectedMinPayloadBytes}).");
        }

        int bitWidth = sig.ByteLength * 8;
        if (sig.BitOffset.HasValue || sig.BitLength.HasValue)
        {
            if (!sig.BitOffset.HasValue || !sig.BitLength.HasValue)
            {
                errors.Add($"Signal '{sig.SignalId}' must specify both bitOffset and bitLength together.");
            }
            else if (sig.BitOffset.Value < 0 || sig.BitLength.Value <= 0 || sig.BitOffset.Value + sig.BitLength.Value > bitWidth)
            {
                errors.Add($"Signal '{sig.SignalId}' bitfield [{sig.BitOffset.Value}..{sig.BitOffset.Value + sig.BitLength.Value}) exceeds {bitWidth}-bit word width.");
            }
            else
            {
                bitWidth = sig.BitLength.Value;
            }
        }

        if (sig.IsSigned && bitWidth < 2)
        {
            errors.Add($"Signed signal '{sig.SignalId}' requires bit width >= 2.");
        }

        if (sig.Scale == 0m)
        {
            errors.Add($"Signal '{sig.SignalId}' has scale 0, which discards raw sensor variation.");
        }

        if (!SupportedUnits.Contains(sig.Unit))
        {
            errors.Add($"Signal '{sig.SignalId}' specifies unsupported or unrecognized unit '{sig.Unit}'.");
        }

        if (string.IsNullOrWhiteSpace(sig.SourceReference))
        {
            errors.Add($"Signal '{sig.SignalId}' is missing sourceReference.");
        }

        if (bitWidth >= 1 && bitWidth <= 32 && sig.ByteLength is (1 or 2 or 4))
        {
            long minRaw = sig.IsSigned ? -(1L << (bitWidth - 1)) : 0L;
            long maxRaw = sig.IsSigned ? (1L << (bitWidth - 1)) - 1L : (1L << bitWidth) - 1L;
            ValidateNumericRangeOverflow(sig, minRaw, maxRaw, errors);
        }

        if (sig.ExpectedExamples.IsDefaultOrEmpty)
        {
            warnings.Add($"Signal '{sig.SignalId}' has no independent expectedExamples test vectors.");
        }
        else
        {
            foreach (VehicleSignalExample ex in sig.ExpectedExamples)
            {
                ValidateExampleVector(sig, ex, errors);
            }

            warnings.Add($"Signal '{sig.SignalId}' embedded expectedExamples establish internal consistency only, not independent OEM verification.");
        }
    }

    private static void ValidateNumericRangeOverflow(VehicleSignalDefinition sig, long minRaw, long maxRaw, List<string> errors)
    {
        try
        {
            decimal minScaled = checked(((decimal)minRaw * sig.Scale) + sig.Offset);
            decimal maxScaled = checked(((decimal)maxRaw * sig.Scale) + sig.Offset);
            if (!VehicleSignalDefinition.TryConvertDecimalToFixedPoint(minScaled, out _, out string? minErr))
            {
                errors.Add($"Signal '{sig.SignalId}' minimum raw bound overflows FixedPointValue: {minErr}");
            }

            if (!VehicleSignalDefinition.TryConvertDecimalToFixedPoint(maxScaled, out _, out string? maxErr))
            {
                errors.Add($"Signal '{sig.SignalId}' maximum raw bound overflows FixedPointValue: {maxErr}");
            }
        }
        catch (OverflowException)
        {
            errors.Add($"Signal '{sig.SignalId}' linear scaling raw*({sig.Scale})+({sig.Offset}) overflows decimal across integer bounds [{minRaw}, {maxRaw}].");
        }
    }

    private static void ValidateExampleVector(VehicleSignalDefinition sig, VehicleSignalExample ex, List<string> errors)
    {
        if (!TryHexToBytes(ex.ResponseHex, out byte[] bytes, out string? hexError))
        {
            errors.Add($"Signal '{sig.SignalId}' expectedExample has invalid hex '{ex.ResponseHex}': {hexError}");
            return;
        }

        if (bytes.Length < 4 || bytes[0] != 0x62)
        {
            errors.Add($"Signal '{sig.SignalId}' expectedExample '{ex.ResponseHex}' must begin with positive UDS response 0x62 + 2-byte DID + data.");
            return;
        }

        ushort exampleDid = (ushort)((bytes[1] << 8) | bytes[2]);
        if (exampleDid != sig.DataIdentifier)
        {
            errors.Add($"Signal '{sig.SignalId}' expectedExample DID 0x{exampleDid:X4} does not match declared DID 0x{sig.DataIdentifier:X4}.");
            return;
        }

        if (!sig.TryDecodeDataBytes(bytes.AsSpan(3), out _, out decimal? actual, out string? decError) || !actual.HasValue)
        {
            errors.Add($"Signal '{sig.SignalId}' expectedExample decode failed: {decError}");
            return;
        }

        if (Math.Abs(actual.Value - ex.ExpectedValue) > 0.000_000_1m)
        {
            errors.Add($"Signal '{sig.SignalId}' expectedExample '{ex.ResponseHex}' decoded to {actual.Value.ToString(CultureInfo.InvariantCulture)}, expected {ex.ExpectedValue.ToString(CultureInfo.InvariantCulture)}.");
        }
    }

    private static bool RangesOverlap(VehicleSignalDefinition a, VehicleSignalDefinition b)
    {
        int aStartBit = (a.ByteOffset * 8) + (a.BitOffset ?? 0);
        int aBitLen = a.BitLength ?? (a.ByteLength * 8);
        int bStartBit = (b.ByteOffset * 8) + (b.BitOffset ?? 0);
        int bBitLen = b.BitLength ?? (b.ByteLength * 8);
        return aStartBit < bStartBit + bBitLen && bStartBit < aStartBit + aBitLen;
    }

    private static VehicleDefinitionValidationResult InvalidResult(string error) =>
        new(
            IsValid: false,
            VehicleDefinitionApplicabilityStatus.InvalidDefinition,
            "Vehicle definition failed validation.",
            [error],
            [],
            Pack: null);

    private static string ReadRequiredString(JsonElement el, string name, List<string> errors, string ctx = "root")
    {
        if (!el.TryGetProperty(name, out JsonElement prop) || prop.ValueKind != JsonValueKind.String)
        {
            errors.Add($"{ctx}.{name} is required and must be a string.");
            return string.Empty;
        }

        string? value = prop.GetString()?.Trim();
        if (string.IsNullOrWhiteSpace(value))
        {
            errors.Add($"{ctx}.{name} cannot be blank.");
            return string.Empty;
        }

        return value;
    }

    private static string? ReadOptionalString(JsonElement el, string name)
    {
        if (!el.TryGetProperty(name, out JsonElement prop) || prop.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (prop.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        string? value = prop.GetString()?.Trim();
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    private static int ReadRequiredInt(JsonElement el, string name, List<string> errors, string ctx)
    {
        if (!el.TryGetProperty(name, out JsonElement prop) || prop.ValueKind != JsonValueKind.Number || !prop.TryGetInt32(out int v))
        {
            errors.Add($"{ctx}.{name} is required and must be a 32-bit integer.");
            return 0;
        }

        return v;
    }

    private static int? ReadOptionalInt(JsonElement el, string name, List<string> errors)
    {
        if (!el.TryGetProperty(name, out JsonElement prop) || prop.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (prop.ValueKind != JsonValueKind.Number || !prop.TryGetInt32(out int v))
        {
            errors.Add($"{name} must be an integer when present.");
            return null;
        }

        return v;
    }

    private static bool ReadRequiredBool(JsonElement el, string name, List<string> errors, string ctx)
    {
        if (!el.TryGetProperty(name, out JsonElement prop) || prop.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            errors.Add($"{ctx}.{name} is required and must be a boolean.");
            return false;
        }

        return prop.GetBoolean();
    }

    private static decimal ReadRequiredDecimal(JsonElement el, string name, List<string> errors, string ctx)
    {
        if (!el.TryGetProperty(name, out JsonElement prop) || prop.ValueKind != JsonValueKind.Number || !prop.TryGetDecimal(out decimal v))
        {
            errors.Add($"{ctx}.{name} is required and must be a decimal number.");
            return 1m;
        }

        return v;
    }

    private static byte ReadByteOrHex(JsonElement el, string name, List<string> errors, string ctx)
    {
        if (!el.TryGetProperty(name, out JsonElement prop))
        {
            errors.Add($"{ctx}.{name} is required.");
            return 0;
        }

        if (prop.ValueKind == JsonValueKind.Number && prop.TryGetByte(out byte b))
        {
            return b;
        }

        if (prop.ValueKind == JsonValueKind.String)
        {
            string s = (prop.GetString() ?? string.Empty).Trim();
            if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            {
                s = s[2..];
            }

            if (byte.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte parsed))
            {
                return parsed;
            }
        }

        errors.Add($"{ctx}.{name} must be a byte integer or 0xHH hex string.");
        return 0;
    }

    private static ushort ReadUInt16OrHex(JsonElement el, string name, List<string> errors, string ctx)
    {
        if (!el.TryGetProperty(name, out JsonElement prop))
        {
            errors.Add($"{ctx}.{name} is required.");
            return 0;
        }

        if (prop.ValueKind == JsonValueKind.Number && prop.TryGetUInt16(out ushort u))
        {
            return u;
        }

        if (prop.ValueKind == JsonValueKind.String)
        {
            string s = (prop.GetString() ?? string.Empty).Trim();
            if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            {
                s = s[2..];
            }

            if (ushort.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ushort parsed))
            {
                return parsed;
            }
        }

        errors.Add($"{ctx}.{name} must be a 16-bit integer or 0xHHHH hex string.");
        return 0;
    }

    private static VehicleSignalByteOrder ReadByteOrder(JsonElement el, string name, List<string> errors, string ctx)
    {
        if (!el.TryGetProperty(name, out JsonElement prop) || prop.ValueKind != JsonValueKind.String)
        {
            errors.Add($"{ctx}.{name} must be 'BigEndian' or 'LittleEndian'.");
            return VehicleSignalByteOrder.BigEndian;
        }

        string s = prop.GetString()?.Trim() ?? string.Empty;
        if (Enum.TryParse(s, ignoreCase: true, out VehicleSignalByteOrder order))
        {
            return order;
        }

        errors.Add($"{ctx}.{name} has unsupported byteOrder '{s}'; expected BigEndian or LittleEndian.");
        return VehicleSignalByteOrder.BigEndian;
    }

    private static VehicleDefinitionVerificationStatus ReadVerificationStatus(
        JsonElement el,
        string name,
        VehicleDefinitionVerificationStatus fallback,
        List<string> errors)
    {
        if (!el.TryGetProperty(name, out JsonElement prop) || prop.ValueKind == JsonValueKind.Null)
        {
            return fallback;
        }

        if (prop.ValueKind == JsonValueKind.String
            && Enum.TryParse(prop.GetString()?.Trim(), ignoreCase: true, out VehicleDefinitionVerificationStatus status))
        {
            return status;
        }

        errors.Add($"Unsupported {name} value.");
        return fallback;
    }

    internal static bool TryHexToBytes(string? hex, out byte[] bytes, out string? error)
    {
        bytes = [];
        if (string.IsNullOrWhiteSpace(hex))
        {
            error = "Hex string is empty.";
            return false;
        }

        string compact = string.Concat(hex.Where(static ch => !char.IsWhiteSpace(ch)));
        if ((compact.Length & 1) != 0)
        {
            error = $"Odd hex character length {compact.Length}.";
            return false;
        }

        try
        {
            bytes = Convert.FromHexString(compact);
            error = null;
            return true;
        }
        catch (FormatException ex)
        {
            error = ex.Message;
            return false;
        }
    }
}
