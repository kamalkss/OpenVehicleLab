using System.Collections.Immutable;
using System.Globalization;
using System.Text;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// Bounded parser for ELM327 / STNxxx adapter responses supporting chunked prompt framing, command echo stripping,
/// explicit adapter error tokens, multi-ECU CAN headers, and single- or multi-frame ISO-TP reassembly.
/// Never converts adapter errors or malformed payloads into empty zero-DTC responses.
/// </summary>
public static class ElmResponseParser
{
    public const int MaxResponseChars = 8192;

    /// <summary>A module may ask to be waited for this many times; more than that is not an answer (CAR-43).</summary>
    public const int MaxPendingReplies = 8;

    /// <summary>
    /// The reply to one read of a named module (gate G4), parsed by the same rules as every other reply. The request is
    /// used only to recognise its echo and "please wait"; nothing here can send it.
    /// </summary>
    public static ElmResponseParseResult ParseModuleRead(ReadOnlySpan<byte> request, string rawResponseText)
    {
        ArgumentOutOfRangeException.ThrowIfZero(request.Length);
        return ParseDiagnosticExchange(
            new ElmApprovedOperation(
                "enhanced.read", Convert.ToHexString(request), "Module read", request[0], null, null, isAdapterConfig: false),
            rawResponseText);
    }

    public static ElmResponseParseResult ParseDiagnosticExchange(
        ElmApprovedOperation operation,
        string rawResponseText,
        bool kLine = false)
    {
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(rawResponseText);

        string[] rawLines = rawResponseText.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        var cleanLines = new List<string>(rawLines.Length);
        bool skippedEcho = false;

        foreach (string line in rawLines)
        {
            string trimmed = line.Trim().TrimStart('\0', '>').Trim();
            if (string.IsNullOrEmpty(trimmed))
            {
                continue;
            }

            if (!skippedEcho && CompactCompare(trimmed, operation.WireCommand))
            {
                skippedEcho = true;
                continue;
            }

            if (trimmed.Equals("SEARCHING...", StringComparison.OrdinalIgnoreCase)
                || trimmed.StartsWith("SEARCHING", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            cleanLines.Add(trimmed);
        }

        if (cleanLines.Count == 0)
        {
            return new ElmResponseParseResult(
                ElmResponseStatus.NoData,
                [],
                rawResponseText,
                "Adapter returned empty response body before prompt '>'.");
        }

        var responderOrder = new List<string>();
        var groupedFrames = new Dictionary<string, List<(byte[] Bytes, string RawLine)>>(StringComparer.Ordinal);
        int anonymousOrdinal = 0;
        ElmResponseStatus? errorStatus = null;
        string? errorDetail = null;

        foreach (string line in cleanLines)
        {
            if (IsAdapterAlert(line))
            {
                return new ElmResponseParseResult(
                    ElmResponseStatus.AdapterReset,
                    [],
                    rawResponseText,
                    $"The adapter restarted or reported a power problem: '{line}'.");
            }

            // A K-line adapter reports its wake-up in front of the first reply.
            if (kLine && line.StartsWith("BUS INIT", StringComparison.OrdinalIgnoreCase) && line.EndsWith("OK", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (TryMatchErrorToken(line, out ElmResponseStatus matchedStatus, out string matchedMsg))
            {
                errorStatus ??= matchedStatus;
                errorDetail ??= matchedMsg;
                continue;
            }

            if (!(kLine
                ? KLineResponseParser.TryParseLine(line, out string ecuKey, out byte[] frameBytes, out string? lineError)
                : TryParseCanLine(line, out ecuKey, out frameBytes, out lineError)))
            {
                return new ElmResponseParseResult(
                    ElmResponseStatus.Malformed,
                    [],
                    rawResponseText,
                    lineError);
            }

            // N5 / R-F11: headerless lines get ordinal keys in line order. Identical lines from different responders
            // stay separate, and the key never depends on a per-process hash.
            if (ecuKey.StartsWith("__anon_", StringComparison.Ordinal))
            {
                ecuKey = "__anon_" + anonymousOrdinal.ToString("D4", CultureInfo.InvariantCulture);
                anonymousOrdinal++;
            }

            if (!groupedFrames.TryGetValue(ecuKey, out List<(byte[], string)>? list))
            {
                list = [];
                groupedFrames[ecuKey] = list;
                responderOrder.Add(ecuKey);
            }

            list.Add((frameBytes, line));
        }

        // CAR-43: "please wait" (7F, the asked service, 78) is not a reply. Set those frames aside.
        var onlyWaited = new List<string>();
        int headerlessWaits = 0;
        foreach (string ecuKey in responderOrder.ToArray())
        {
            bool anonymous = ecuKey.StartsWith("__anon_", StringComparison.Ordinal);
            List<(byte[] Bytes, string RawLine)> frames = groupedFrames[ecuKey];
            int waits = frames.RemoveAll(f => IsPleaseWait(f.Bytes, operation.ExpectedService, hasCanHeader: !anonymous && !kLine));

            // Headerless lines cannot be told apart by module, so their waits share one limit.
            if (anonymous)
            {
                headerlessWaits += waits;
            }

            if ((anonymous ? headerlessWaits : waits) > MaxPendingReplies)
            {
                return new ElmResponseParseResult(
                    ElmResponseStatus.Malformed,
                    [],
                    rawResponseText,
                    $"{(anonymous ? "A module" : $"Module {ecuKey}")} asked to wait more than {MaxPendingReplies} times.");
            }

            if (frames.Count == 0)
            {
                if (!anonymous)
                {
                    onlyWaited.Add(ecuKey);
                }

                responderOrder.Remove(ecuKey);
            }
        }

        string waitDetail = $"Module {string.Join(", ", onlyWaited)} asked to wait and no answer arrived.";
        if (responderOrder.Count == 0 && (onlyWaited.Count > 0 || headerlessWaits > 0) && !errorStatus.HasValue)
        {
            return new ElmResponseParseResult(
                ElmResponseStatus.Timeout, [], rawResponseText, onlyWaited.Count > 0 ? waitDetail : "A module asked to wait and no answer arrived.");
        }

        if (responderOrder.Count == 0)
        {
            return new ElmResponseParseResult(
                errorStatus ?? ElmResponseStatus.NoData,
                [],
                rawResponseText,
                errorDetail ?? "No valid ECU frames decoded.");
        }

        var responders = ImmutableArray.CreateBuilder<ElmParsedResponderPayload>(responderOrder.Count);
        foreach (string ecuKey in responderOrder)
        {
            List<(byte[] Bytes, string RawLine)> frames = groupedFrames[ecuKey];
            string? publicEcu = ecuKey.StartsWith("__anon_", StringComparison.Ordinal) ? null : ecuKey;
            string joinedRaw = string.Join(" | ", frames.Select(static f => f.RawLine));

            bool isIsoTp = false;
            if (!(kLine
                ? KLineResponseParser.TryAssemble([.. frames.Select(static f => f.Bytes)], out ImmutableArray<byte> assembled, out string? isoTpError)
                : TryAssembleEcuPayload(frames, publicEcu is not null, out assembled, out isIsoTp, out isoTpError)))
            {
                return new ElmResponseParseResult(
                    ElmResponseStatus.Malformed,
                    [],
                    rawResponseText,
                    isoTpError);
            }

            responders.Add(new ElmParsedResponderPayload(publicEcu, assembled, isIsoTp, joinedRaw));
        }

        // R-F10: valid data is kept even when the adapter also reported an error. The status is not Ok, so
        // consumers that trust only Ok never treat it as a clean measurement; AN1 can exclude it explicitly.
        if (errorStatus.HasValue)
        {
            return new ElmResponseParseResult(
                ElmResponseStatus.PartialWithAdapterError,
                responders.ToImmutable(),
                rawResponseText,
                $"Adapter error ({errorStatus.Value}) alongside data: {errorDetail}");
        }

        // A module that never answered must not disappear behind one that did.
        if (onlyWaited.Count > 0)
        {
            return new ElmResponseParseResult(
                ElmResponseStatus.PartialWithAdapterError,
                responders.ToImmutable(),
                rawResponseText,
                waitDetail);
        }

        return new ElmResponseParseResult(
            ElmResponseStatus.Ok,
            responders.ToImmutable(),
            rawResponseText,
            ErrorDetail: null);
    }

    /// <param name="shortest">The shortest length a First Frame may declare. One byte less with an address byte.</param>
    internal static bool TryAssembleEcuPayload(
        List<(byte[] Bytes, string RawLine)> frames,
        bool hasCanHeader,
        out ImmutableArray<byte> payload,
        out bool isIsoTpReassembled,
        out string? error,
        int shortest = 8)
    {
        payload = [];
        isIsoTpReassembled = false;
        error = null;

        if (frames.Count == 1)
        {
            byte[] f = frames[0].Bytes;

            // A lone First Frame (0x1N) means the multi-frame reply is incomplete: never accept its PCI bytes as payload (N3, R-F9).
            if (hasCanHeader && f.Length >= 2 && (f[0] & 0xF0) == 0x10)
            {
                int declared = ((f[0] & 0x0F) << 8) | f[1];
                error = $"TruncatedMultiFrame: First Frame declared {declared} bytes but no Consecutive Frames were received.";
                return false;
            }

            if (hasCanHeader && f.Length >= 3 && f[0] is >= 0x01 and <= 0x07 && (1 + f[0]) <= f.Length && f[1] is (>= 0x41 and <= 0x6F) or 0x7F)
            {
                payload = [.. f.AsSpan(1, f[0])];
                return true;
            }

            payload = [.. f];
            return true;
        }

        // Multiple lines from the same ECU: verify First Frame (0x1N len) + Consecutive Frames (0x2N)
        byte[] ff = frames[0].Bytes;
        if (!hasCanHeader || ff.Length < 4 || (ff[0] & 0xF0) != 0x10)
        {
            error = $"Multiple lines returned for one responder without ISO-TP First Frame header (byte0=0x{(ff.Length > 0 ? ff[0] : 0):X2}).";
            return false;
        }

        int declaredLen = ((ff[0] & 0x0F) << 8) | ff[1];
        if (declaredLen < shortest || declaredLen > 4095)
        {
            error = $"Invalid ISO-TP First Frame total length {declaredLen}.";
            return false;
        }

        var assembled = new List<byte>(declaredLen);
        assembled.AddRange(ff.AsSpan(2));
        byte expectedSeq = 1;

        for (int i = 1; i < frames.Count; i++)
        {
            byte[] cf = frames[i].Bytes;
            if (cf.Length < 2 || (cf[0] & 0xF0) != 0x20)
            {
                error = $"Expected ISO-TP Consecutive Frame (0x2N) at frame #{i + 1}, got 0x{(cf.Length > 0 ? cf[0] : 0):X2}.";
                return false;
            }

            if ((cf[0] & 0x0F) != (expectedSeq & 0x0F))
            {
                error = $"ISO-TP sequence mismatch at frame #{i + 1}: expected {(expectedSeq & 0x0F):X1}, got {(cf[0] & 0x0F):X1}.";
                return false;
            }

            assembled.AddRange(cf.AsSpan(1));
            expectedSeq = (byte)((expectedSeq + 1) & 0x0F);
        }

        if (assembled.Count < declaredLen)
        {
            error = $"TruncatedMultiFrame: received {assembled.Count} of {declaredLen} declared bytes.";
            return false;
        }

        payload = [.. assembled.Take(declaredLen)];
        isIsoTpReassembled = true;
        return true;
    }

    private static bool TryParseCanLine(
        string line,
        out string ecuKey,
        out byte[] bytes,
        out string? error)
    {
        ecuKey = string.Empty;
        bytes = [];
        error = null;

        string[] tokens = line.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0)
        {
            error = "Empty data line.";
            return false;
        }

        int byteStartIdx = 0;
        // A real ELM327 prints a 29-bit reply address as four separate bytes: "18 DA F1 10".
        // Besides 18 DA, ISO 15765-4 normal fixed addressing at another priority: <priority> DA F1 <module>. A priority
        // byte is at most 0x1F and a headerless reply starts at 0x41 or higher, so data is never taken for a header.
        if (tokens is ["18", "DA", { Length: 2 }, { Length: 2 }, _, ..]
            || (tokens is [['0' or '1', _] priority, "DA", "F1", { Length: 2 }, _, ..] && IsAllHex(priority)))
        {
            tokens = [string.Concat(tokens[..4]), .. tokens[4..]];
        }

        if (tokens.Length >= 2 && (tokens[0].Length == 3 || tokens[0].Length == 8) && IsAllHex(tokens[0]))
        {
            ecuKey = tokens[0].ToUpperInvariant();
            byteStartIdx = 1;
        }
        else
        {
            // Keep headerless lines unmerged if line contains a standalone payload
            ecuKey = "__anon_";
        }

        var parsed = new List<byte>(tokens.Length - byteStartIdx);
        for (int i = byteStartIdx; i < tokens.Length; i++)
        {
            string tok = tokens[i];
            if ((tok.Length & 1) != 0 || !IsAllHex(tok))
            {
                error = $"Malformed hex byte token '{tok}' in adapter line '{line}'.";
                return false;
            }

            for (int c = 0; c < tok.Length; c += 2)
            {
                parsed.Add(byte.Parse(tok.AsSpan(c, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
            }
        }

        if (parsed.Count == 0)
        {
            error = $"Line '{line}' contained CAN header without payload bytes.";
            return false;
        }

        bytes = parsed.ToArray();
        return true;
    }

    /// <summary>With a CAN header the frame carries its length byte; without one the adapter has already removed it.</summary>
    private static bool IsPleaseWait(byte[] frame, byte? service, bool hasCanHeader)
    {
        if (!service.HasValue)
        {
            return false;
        }

        ReadOnlySpan<byte> reply = frame;
        if (hasCanHeader)
        {
            if (reply.Length < 4 || reply[0] != 0x03)
            {
                return false;
            }

            reply = reply[1..4];
        }

        return reply.Length == 3 && reply[0] == 0x7F && reply[1] == service.Value && reply[2] == 0x78;
    }

    /// <summary>Messages after which the adapter's settings (headers, protocol) can no longer be trusted.</summary>
    private static bool IsAdapterAlert(string line) =>
        line.Equals("LV RESET", StringComparison.OrdinalIgnoreCase)
        || line.TrimStart('!').Equals("ACT ALERT", StringComparison.OrdinalIgnoreCase)
        || line.TrimStart('!').Equals("LP ALERT", StringComparison.OrdinalIgnoreCase)
        || line.StartsWith("ELM327 v", StringComparison.OrdinalIgnoreCase);

    private static bool TryMatchErrorToken(string line, out ElmResponseStatus status, out string message)
    {
        if (line.Equals("?", StringComparison.Ordinal))
        {
            status = ElmResponseStatus.UnknownCommand;
            message = "Adapter rejected command with '?'.";
            return true;
        }

        if (line.Contains("NO DATA", StringComparison.OrdinalIgnoreCase))
        {
            status = ElmResponseStatus.NoData;
            message = "Adapter reported NO DATA.";
            return true;
        }

        if (line.Contains("UNABLE TO CONNECT", StringComparison.OrdinalIgnoreCase))
        {
            status = ElmResponseStatus.UnableToConnect;
            message = "Adapter reported UNABLE TO CONNECT.";
            return true;
        }

        if (line.Contains("BUS INIT", StringComparison.OrdinalIgnoreCase))
        {
            status = ElmResponseStatus.BusInitError;
            message = $"Adapter reported bus initialization error: '{line}'.";
            return true;
        }

        if (line.Contains("CAN ERROR", StringComparison.OrdinalIgnoreCase)
            || line.Contains("BUS ERROR", StringComparison.OrdinalIgnoreCase)
            || line.Contains("FB ERROR", StringComparison.OrdinalIgnoreCase))
        {
            status = ElmResponseStatus.CanError;
            message = $"Adapter reported bus error: '{line}'.";
            return true;
        }

        if (line.Equals("BLOCKED AFTER TIMEOUT", StringComparison.Ordinal))
        {
            status = ElmResponseStatus.Stopped;
            message = "Not asked: this request got no complete answer before. Connect again to ask it again.";
            return true;
        }

        if (line.Contains("STOPPED", StringComparison.OrdinalIgnoreCase))
        {
            status = ElmResponseStatus.Stopped;
            message = "Adapter reported STOPPED.";
            return true;
        }

        if (line.Contains("BUFFER FULL", StringComparison.OrdinalIgnoreCase)
            || line.Contains("DATA ERROR", StringComparison.OrdinalIgnoreCase)
            || line.Contains("<RX ERROR", StringComparison.OrdinalIgnoreCase))
        {
            status = ElmResponseStatus.ProtocolError;
            message = $"Adapter reported protocol/buffer error: '{line}'.";
            return true;
        }

        status = ElmResponseStatus.Ok;
        message = string.Empty;
        return false;
    }

    private static bool CompactCompare(string line, string command)
    {
        string a = string.Concat(line.Where(static ch => !char.IsWhiteSpace(ch)));
        return string.Equals(a, command, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsAllHex(string s)
    {
        foreach (char c in s)
        {
            bool ok = c is (>= '0' and <= '9') or (>= 'A' and <= 'F') or (>= 'a' and <= 'f');
            if (!ok)
            {
                return false;
            }
        }

        return s.Length > 0;
    }
}
