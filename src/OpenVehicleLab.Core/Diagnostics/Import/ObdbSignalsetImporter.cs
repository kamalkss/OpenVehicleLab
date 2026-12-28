using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace OpenVehicleLab.Core.Diagnostics.Import;

/// <summary>The car the file is for. An OBDb signalset does not say it, so the person importing does.</summary>
public sealed record ObdbImportOptions(string Manufacturer, string Model, int? ModelYear = null);

public sealed record ObdbSkippedItem(string Item, string Reason);

/// <summary><paramref name="Pack"/> is null when nothing could be imported.</summary>
public sealed record ObdbImportResult(VehicleDefinitionPack? Pack, ImmutableArray<ObdbSkippedItem> Skipped, ImmutableArray<string> Errors);

/// <summary>
/// CAR-29: reads a user-supplied OBDb v3 signalset into level 0 candidates. No OBDb data ships with the app.
/// Assumed, because the published schema does not say: <c>bix</c> counts from the first data byte after the echoed
/// identifier, and a value is raw × mul ÷ div + add. A candidate is only asked for after two anchors agree.
/// </summary>
public static class ObdbSignalsetImporter
{
    public const int MaxJsonBytes = 256 * 1024;

    private const string Attribution =
        "Vehicle signal definitions from the OBDb (https://github.com/OBDb), by OBDb contributors, licensed under CC BY-SA 4.0 " +
        "(https://creativecommons.org/licenses/by-sa/4.0/). Converted to ovl.vehicle-def.v2.";

    private static readonly Dictionary<string, string> Units = new(StringComparer.Ordinal)
    {
        ["rpm"] = "rpm", ["celsius"] = "degC", ["fahrenheit"] = "degF", ["kilopascal"] = "kPa", ["psi"] = "psi", ["bars"] = "bar",
        ["percent"] = "pct", ["gramsPerSecond"] = "g/s", ["milligramsPerStroke"] = "mg/str", ["degrees"] = "deg",
        ["kilometersPerHour"] = "km/h", ["kilometers"] = "km", ["milesPerHour"] = "mph", ["volts"] = "V", ["millivolts"] = "mV",
        ["amps"] = "A", ["milliamps"] = "mA", ["milliseconds"] = "ms", ["seconds"] = "s", ["scalar"] = "ratio",
        ["offon"] = "bool", ["onoff"] = "bool", ["yesno"] = "bool", ["noyes"] = "bool",
    };

    public static ObdbImportResult Import(string json, ObdbImportOptions options)
    {
        ArgumentNullException.ThrowIfNull(json);
        ArgumentNullException.ThrowIfNull(options);
        if (Encoding.UTF8.GetByteCount(json) > MaxJsonBytes)
        {
            return Refused($"The file is over the size limit of {MaxJsonBytes.ToString(CultureInfo.InvariantCulture)} bytes.");
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 16, AllowDuplicateProperties = false });
        }
        catch (JsonException)
        {
            return Refused("The file is not valid JSON, is nested too deeply or names a property twice.");
        }

        using (document)
        {
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("commands", out JsonElement commands)
                || commands.ValueKind != JsonValueKind.Array)
            {
                return Refused("The file has no 'commands' list.");
            }

            var skipped = ImmutableArray.CreateBuilder<ObdbSkippedItem>();
            var signals = ImmutableArray.CreateBuilder<VehicleSignalDefinition>();
            int number = 0;
            foreach (JsonElement command in commands.EnumerateArray())
            {
                number++;
                ReadCommand(command, $"command {number.ToString(CultureInfo.InvariantCulture)}", options, signals, skipped);
            }

            string notice = Text(root, "notice") is { } own ? $"{Attribution} Notice of the file: {WithoutVehicleNumbers(own)}" : Attribution;
            return Pack(options, notice, signals.ToImmutable(), skipped);
        }
    }

    private static ObdbImportResult Refused(string error) => new(null, [], [error]);

    private static ObdbImportResult Pack(
        ObdbImportOptions options, string notice, ImmutableArray<VehicleSignalDefinition> signals, ImmutableArray<ObdbSkippedItem>.Builder skipped)
    {
        if (signals.IsEmpty)
        {
            return new(null, skipped.ToImmutable(), []);
        }

        var pack = new VehicleDefinitionPack(VehicleDefinitionPack.FormatVersion2, "obdb.import", "1", options.Manufacturer, options.Model,
            Generation: null, options.ModelYear, options.ModelYear, Market: null, Engine: null, EcuIdentity: null, CalibrationRestriction: null,
            DiagnosticProtocol: null, VehicleDefinitionVerificationStatus.Candidate, notice, signals);
        VehicleDefinitionValidationResult checkedPack = VehicleDefinitionLoader.ValidatePack(pack);
        return checkedPack.IsValid
            ? new(pack, skipped.ToImmutable(), [])
            : new(null, skipped.ToImmutable(), checkedPack.Errors);
    }

    private static void ReadCommand(JsonElement command, string where, ObdbImportOptions options,
        ImmutableArray<VehicleSignalDefinition>.Builder signals, ImmutableArray<ObdbSkippedItem>.Builder skipped)
    {
        if (command.ValueKind != JsonValueKind.Object || Request(command, out byte service, out ushort identifier) is var problem && problem is not null)
        {
            skipped.Add(new(where, command.ValueKind != JsonValueKind.Object ? "not an object" : Problem(command)));
            return;
        }

        where = string.Create(CultureInfo.InvariantCulture, $"{where} ({service:X2} {identifier:X4})");
        if (!ForThisYear(command, options.ModelYear))
        {
            skipped.Add(new(where, "not for the given model year"));
            return;
        }

        if (command.TryGetProperty("proto", out _) && Text(command, "proto")?.StartsWith("15765", StringComparison.Ordinal) != true)
        {
            skipped.Add(new(where, "only CAN is supported"));
            return;
        }

        if (Address(command) is not { } address)
        {
            skipped.Add(new(where, "the module address is not one that may be asked"));
            return;
        }

        if (!command.TryGetProperty("signals", out JsonElement list) || list.ValueKind != JsonValueKind.Array)
        {
            skipped.Add(new(where, "no signals"));
            return;
        }

        // The reply must be at least as long as the furthest bit any of its signals names.
        int payload = 1;
        foreach (JsonElement signal in list.EnumerateArray())
        {
            if (signal.ValueKind == JsonValueKind.Object && signal.TryGetProperty("fmt", out JsonElement fmt) && fmt.ValueKind == JsonValueKind.Object
                && Integer(fmt, "bix", 0) is >= 0 and < 32768 and { } bix && Integer(fmt, "len", null) is > 0 and <= 64 and { } len)
            {
                payload = Math.Max(payload, Math.Min(4092, (bix + len + 7) / 8));
            }
        }

        int number = 0;
        foreach (JsonElement signal in list.EnumerateArray())
        {
            number++;
            string item = $"{where}, signal {number.ToString(CultureInfo.InvariantCulture)}";
            (VehicleSignalDefinition? read, string? reason) = ReadSignal(signal, service, identifier, address, payload);
            reason ??= signals.Count >= VehicleDefinitionLoader.MaxSignals ? "the pack is full"
                : signals.Any(s => s.SignalId.Equals(read!.SignalId, StringComparison.OrdinalIgnoreCase)) ? "the id is used twice"
                : signals.Any(s => s.ServiceId == service && s.DataIdentifier == identifier && s.Module == read!.Module
                    && s.ByteOffset < read.ByteOffset + read.ByteLength && read.ByteOffset < s.ByteOffset + s.ByteLength) ? "it overlaps another signal"
                : null;
            if (reason is null)
            {
                signals.Add(read!);
            }
            else
            {
                skipped.Add(new(item, reason));
            }
        }
    }

    private static string? Request(JsonElement command, out byte service, out ushort identifier)
    {
        (service, identifier) = (0, 0);
        if (!command.TryGetProperty("cmd", out JsonElement cmd) || cmd.ValueKind != JsonValueKind.Object || cmd.EnumerateObject().Count() != 1)
        {
            return "not one read request";
        }

        JsonProperty only = cmd.EnumerateObject().First();
        if (only.Name == "01")
        {
            return "a standard reading, which the app already has";
        }

        int digits = only.Name == "22" ? 4 : only.Name == "21" ? 2 : 0;
        if (digits == 0 || only.Value.ValueKind != JsonValueKind.String || only.Value.GetString() is not { } text || text.Length != digits
            || !ushort.TryParse(text, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out identifier))
        {
            return "not a service 21 or 22 read";
        }

        service = byte.Parse(only.Name, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
        return service == 0x22 && EnhancedReadGuard.IsVehicleNumber(identifier) ? "asks for the vehicle number, which is never read" : null;
    }

    private static string Problem(JsonElement command) => Request(command, out _, out _)!;

    private static bool ForThisYear(JsonElement command, int? year)
    {
        if (!command.TryGetProperty("filter", out JsonElement filter))
        {
            return true;
        }

        if (year is not { } y || filter.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        bool named = filter.TryGetProperty("years", out JsonElement years) && years.ValueKind == JsonValueKind.Array
            && years.EnumerateArray().Any(v => v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int one) && one == y);
        int? from = Integer(filter, "from", null), to = Integer(filter, "to", null);
        return named || ((from is not null || to is not null) && y >= (from ?? y) && y <= (to ?? y));
    }

    private sealed record ModuleAddress(string Tx, string Rx, byte? Extended, byte? Tester);

    private static ModuleAddress? Address(JsonElement command)
    {
        string? header = Text(command, "hdr")?.ToUpperInvariant();
        string? reply = Text(command, "rax")?.ToUpperInvariant();
        if (header is null || !TryByte(command, "eax", out byte? extended) || !TryByte(command, "tst", out byte? tester))
        {
            return null;
        }

        string tx, rx;
        if (header.Length == 3 && uint.TryParse(header, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out uint request) && tester is null)
        {
            (tx, rx) = (header, reply ?? (request + 8).ToString("X3", CultureInfo.InvariantCulture));
        }
        else if (header.Length == 4 && header.StartsWith("DA", StringComparison.Ordinal))
        {
            string from = (tester ?? 0xF1).ToString("X2", CultureInfo.InvariantCulture);
            (tx, rx) = ($"18{header}{from}", $"18DA{from}{header[2..]}");
            if (reply is not null && (reply.Length > 8 || !rx.EndsWith(reply, StringComparison.Ordinal)))
            {
                return null;
            }
        }
        else
        {
            return null;
        }

        return EnhancedReadGuard.AddressProblem(new EnhancedTarget(tx, rx, extended)) is null ? new(tx, rx, extended, tester) : null;
    }

    private static (VehicleSignalDefinition?, string?) ReadSignal(
        JsonElement signal, byte service, ushort identifier, ModuleAddress address, int payload)
    {
        if (signal.ValueKind != JsonValueKind.Object || !signal.TryGetProperty("fmt", out JsonElement fmt) || fmt.ValueKind != JsonValueKind.Object)
        {
            return (null, "no fmt object");
        }

        string? id = Text(signal, "id");
        string name = Text(signal, "name") ?? "";
        if (id is null || !IsSignalName(id) || WithoutVehicleNumbers(id) != id)
        {
            return (null, "the id is missing or not a plain name");
        }

        if (fmt.TryGetProperty("map", out _))
        {
            return (null, "a list of named states is not supported");
        }

        if (Integer(fmt, "bix", 0) is not (>= 0 and < 32768 and { } bix) || Integer(fmt, "len", null) is not (> 0 and <= 64 and { } len))
        {
            return (null, "its place in the reply is missing or impossible");
        }

        if (bix % 8 != 0 || len is not (8 or 16 or 32))
        {
            return (null, "only whole bytes (1, 2 or 4) starting on a byte are supported");
        }

        if (Text(fmt, "unit") is not { } unit || !Units.TryGetValue(unit, out string? known))
        {
            return (null, "the unit is missing or not supported");
        }

        if (Number(fmt, "mul", 1m) is not { } mul || Number(fmt, "div", 1m) is not { } div || Number(fmt, "add", 0m) is not { } add
            || mul == 0m || div == 0m || Math.Abs(mul) > 1_000_000_000m || Math.Abs(add) > 1_000_000_000m || Math.Abs(div) < 0.000001m)
        {
            return (null, "the scale is zero, missing or out of range");
        }

        decimal scale = Math.Round(mul / div, 12);
        if (scale == 0m)
        {
            return (null, "the scale is zero, missing or out of range");
        }

        bool Flag(string property) => fmt.TryGetProperty(property, out JsonElement value) && value.ValueKind == JsonValueKind.True;
        return (new VehicleSignalDefinition($"obdb.{id}", WithoutVehicleNumbers(name.Length == 0 ? id : name), "OBDb import",
            service, identifier, payload, bix / 8, len / 8, BitOffset: null, BitLength: null, Flag("sign"),
            Flag("blsb") ? VehicleSignalByteOrder.LittleEndian : VehicleSignalByteOrder.BigEndian, scale, add, known,
            string.Create(CultureInfo.InvariantCulture, $"OBDb signalset supplied by the user, service {service:X2} identifier {identifier:X4}"),
            VehicleDefinitionVerificationStatus.Candidate, [])
        {
            Level = 0,
            VerificationState = SignalVerificationState.Candidate,
            TxCanId = address.Tx,
            RxCanId = address.Rx,
            ExtendedAddress = address.Extended,
            TesterAddress = address.Tester,
        }, null);
    }

    private static string? Text(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static int? Integer(JsonElement parent, string name, int? absent) =>
        !parent.TryGetProperty(name, out JsonElement value) ? absent
        : value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int number) ? number : null;

    private static decimal? Number(JsonElement parent, string name, decimal absent) =>
        !parent.TryGetProperty(name, out JsonElement value) ? absent
        : value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out decimal number) ? number : null;

    private static bool TryByte(JsonElement parent, string name, out byte? result)
    {
        result = null;
        if (!parent.TryGetProperty(name, out _))
        {
            return true;
        }

        if (Text(parent, name) is { Length: 2 } text && byte.TryParse(text, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out byte value))
        {
            result = value;
        }

        return result is not null;
    }

    private static bool IsSignalName(string id) =>
        id.Length is > 0 and <= 64 && id.All(static c => char.IsAsciiLetterOrDigit(c) || c is '_' or '.' or '-');

    /// <summary>17 letters and digits without I, O or Q, with at least one of each, standing alone.</summary>
    private static string WithoutVehicleNumbers(string text)
    {
        var result = new StringBuilder(text.Length);
        int start = 0;
        for (int i = 0; i <= text.Length; i++)
        {
            if (i < text.Length && char.IsAsciiLetterOrDigit(text[i]))
            {
                continue;
            }

            string word = text[start..i];
            bool isVehicleNumber = word.Length == 17 && word.Any(char.IsAsciiDigit) && word.Any(char.IsAsciiLetter)
                && !word.Any(static c => char.ToUpperInvariant(c) is 'I' or 'O' or 'Q');
            result.Append(isVehicleNumber ? "[removed]" : word);
            if (i < text.Length)
            {
                result.Append(text[i]);
            }

            start = i + 1;
        }

        return result.ToString();
    }
}
