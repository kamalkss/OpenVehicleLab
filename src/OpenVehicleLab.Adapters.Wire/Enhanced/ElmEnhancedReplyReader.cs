using System.Collections.Immutable;
using System.Globalization;
using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Adapters.Wire.Enhanced;

/// <summary>Turns the adapter's text for one read into the module's reply.</summary>
internal static class ElmEnhancedReplyReader
{
    /// <exception cref="IOException">The adapter reported an error of its own, so the link cannot be trusted.</exception>
    public static ElmEnhancedReply Read(EnhancedTarget target, ReadOnlySpan<byte> request, string text)
    {
        ElmEnhancedReply reply = target.ExtendedAddress is null
            ? Standard(target, request, text)
            : Extended(target, request, text);
        return reply.Kind == ElmEnhancedReplyKind.Answer && !Fits(request, reply.Payload.AsSpan())
            ? ElmEnhancedReply.Without(ElmEnhancedReplyKind.Unreadable)
            : reply;
    }

    private static ElmEnhancedReply Standard(EnhancedTarget target, ReadOnlySpan<byte> request, string text)
    {
        ElmResponseParseResult parsed = ElmResponseParser.ParseModuleRead(request, text);
        return parsed.Status switch
        {
            ElmResponseStatus.Ok => parsed.Responders is [var only]
                && string.Equals(only.SourceEcu, target.RxCanId, StringComparison.OrdinalIgnoreCase)
                    ? new ElmEnhancedReply(ElmEnhancedReplyKind.Answer, only.ApplicationPayload)
                    : ElmEnhancedReply.Without(ElmEnhancedReplyKind.Unreadable),
            ElmResponseStatus.NoData => ElmEnhancedReply.Without(ElmEnhancedReplyKind.Silent),
            ElmResponseStatus.Timeout => ElmEnhancedReply.Without(ElmEnhancedReplyKind.Pending),
            ElmResponseStatus.Malformed => ElmEnhancedReply.Without(ElmEnhancedReplyKind.Unreadable),
            _ => throw Untrusted(parsed.Status.ToString()),
        };
    }

    /// <summary>Behind the gateway every frame starts with the module's own byte, which the standard parser cannot read.</summary>
    private static ElmEnhancedReply Extended(EnhancedTarget target, ReadOnlySpan<byte> request, string text)
    {
        string echo = Convert.ToHexString(request);
        string pleaseWait = string.Create(
            CultureInfo.InvariantCulture, $"{target.RxCanId} {target.ExtendedAddress:X2} 03 7F {request[0]:X2} 78");
        var frames = new List<string>();
        int waits = 0;
        bool silent = false;
        foreach (string raw in text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            string line = raw.Trim().TrimStart('\0', '>').Trim();
            if (line.Length == 0 || line.StartsWith("SEARCHING", StringComparison.OrdinalIgnoreCase)
                || string.Equals(line, echo, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (line.Contains("NO DATA", StringComparison.OrdinalIgnoreCase))
            {
                silent = true;
            }
            else if (!IsFrame(line))
            {
                throw Untrusted(line);
            }
            else if (line.StartsWith(pleaseWait, StringComparison.OrdinalIgnoreCase))
            {
                waits++;
            }
            else
            {
                frames.Add(line);
            }
        }

        if (waits > ElmResponseParser.MaxPendingReplies)
        {
            return ElmEnhancedReply.Without(ElmEnhancedReplyKind.Unreadable);
        }

        if (frames.Count == 0)
        {
            return ElmEnhancedReply.Without(waits > 0 ? ElmEnhancedReplyKind.Pending
                : silent ? ElmEnhancedReplyKind.Silent
                : ElmEnhancedReplyKind.Unreadable);
        }

        return !silent && IsoTpExtendedReassembler.Reassemble(frames) is [{ Error: null } only]
            && string.Equals(only.Module, target.Module, StringComparison.OrdinalIgnoreCase)
                ? new ElmEnhancedReply(ElmEnhancedReplyKind.Answer, only.Payload)
                : ElmEnhancedReply.Without(ElmEnhancedReplyKind.Unreadable);
    }

    private static bool IsFrame(string line)
    {
        string[] tokens = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return tokens.Length >= 3 && tokens[0].Length == 3 && tokens[0].All(char.IsAsciiHexDigit)
            && tokens.Skip(1).All(static t => t.Length == 2 && t.All(char.IsAsciiHexDigit));
    }

    /// <summary>A refusal of this service, or a positive reply that repeats what was asked.</summary>
    private static bool Fits(ReadOnlySpan<byte> request, ReadOnlySpan<byte> reply)
    {
        if (reply is [0x7F, var refused, _])
        {
            return refused == request[0];
        }

        // How many bytes after the service byte a positive reply repeats.
        int repeated = request[0] switch
        {
            0x03 or 0x07 or 0x18 => 0,
            0x01 or 0x09 => 1,
            0x19 => request[1] is 0x04 or 0x06 ? 4 : 1,
            0x21 => 1,
            _ => 2,
        };
        return reply.Length > repeated && reply[0] == request[0] + 0x40
            && reply.Slice(1, repeated).SequenceEqual(request.Slice(1, repeated));
    }

    private static IOException Untrusted(string what) =>
        new($"The adapter reported a problem ({(what.Length > 64 ? what[..64] : what)}), so the connection was closed.");
}
