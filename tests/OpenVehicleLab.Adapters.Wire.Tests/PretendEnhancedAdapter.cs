using System.Globalization;
using System.IO;
using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Adapters.Wire.Tests;

/// <summary>
/// An invented ELM327 with several modules behind it. It remembers how it was addressed and answers as an adapter with
/// headers on prints: one line for each CAN frame. A question nobody set an answer for gets NO DATA.
/// </summary>
internal sealed class PretendEnhancedAdapter : IElmTextTransport
{
    private readonly Queue<string> _chunks = new();
    private string _header = string.Empty;
    private string _extended = string.Empty;

    /// <summary>Keyed "address request", such as "7E0 2101", "750:2A 2130" or "DA10F1 1902FF".</summary>
    public Dictionary<string, Queue<string>> Answers { get; } = [];

    /// <summary>Raw adapter text for one command, used before anything else.</summary>
    public Dictionary<string, string> Raw { get; } = [];

    /// <summary>For a module that does not answer eight above the address it is asked on.</summary>
    public Dictionary<string, string> ReplyIds { get; } = [];

    public List<string> Commands { get; } = [];
    public List<string> Asked { get; } = [];
    public string? FailOn { get; set; }
    public int Disposals { get; private set; }

    /// <summary>Adds answers, as application payloads in hex, given in turn; the last one repeats.</summary>
    public PretendEnhancedAdapter Answer(string key, params string[] payloads)
    {
        Answers[key] = new Queue<string>(payloads);
        return this;
    }

    public ValueTask WriteCommandAsync(string commandWithTerminator, CancellationToken cancellationToken)
    {
        string command = commandWithTerminator.TrimEnd('\r');
        Commands.Add(command);
        if (command == FailOn)
        {
            throw new IOException("pretend link lost");
        }

        _chunks.Clear();
        string reply = Raw.TryGetValue(command, out string? raw) ? raw : Reply(command) + "\r\r>";
        for (int at = 0; at < reply.Length; at += 20)
        {
            _chunks.Enqueue(reply.Substring(at, Math.Min(20, reply.Length - at)));
        }

        return ValueTask.CompletedTask;
    }

    public async ValueTask<string?> ReadChunkAsync(CancellationToken cancellationToken)
    {
        if (_chunks.TryDequeue(out string? chunk))
        {
            return chunk;
        }

        await Task.Delay(Timeout.Infinite, cancellationToken);
        return null;
    }

    public ValueTask DisposeAsync()
    {
        Disposals++;
        return ValueTask.CompletedTask;
    }

    private string Reply(string command)
    {
        if (command.StartsWith("AT", StringComparison.Ordinal))
        {
            if (command == "ATZ")
            {
                _header = _extended = string.Empty;
                return "ELM327 v1.5";
            }

            if (command.StartsWith("ATSH ", StringComparison.Ordinal))
            {
                _header = command[5..];
            }
            else if (command.StartsWith("ATCEA", StringComparison.Ordinal))
            {
                _extended = command[5..].Trim();
            }

            return "OK";
        }

        string address = _extended.Length > 0 ? $"{_header}:{_extended}" : _header;
        Asked.Add($"{address} {command}");
        if (!Answers.TryGetValue($"{address} {command}", out Queue<string>? turns))
        {
            return "NO DATA";
        }

        string payload = turns.Count > 1 ? turns.Dequeue() : turns.Peek();
        string from = _header.Length == 3
            ? ReplyIds.GetValueOrDefault(_header) ?? (int.Parse(_header, NumberStyles.HexNumber, CultureInfo.InvariantCulture) + 8).ToString("X3", CultureInfo.InvariantCulture)
            : $"18 DA {_header[4..]} {_header[2..4]}";
        return string.Join('\r', Frames(Convert.FromHexString(payload), _extended.Length > 0).Select(f => $"{from} {(_extended.Length > 0 ? _extended + " " : "")}{f}"));
    }

    private static IEnumerable<string> Frames(byte[] payload, bool extended)
    {
        static string Bytes(IEnumerable<byte> bytes) => string.Join(' ', bytes.Select(static b => b.ToString("X2", CultureInfo.InvariantCulture)));

        int room = extended ? 6 : 7;
        if (payload.Length <= room)
        {
            yield return Bytes([(byte)payload.Length, .. payload]);
            yield break;
        }

        int first = room - 1;
        yield return Bytes([(byte)(0x10 | (payload.Length >> 8)), (byte)payload.Length, .. payload.Take(first)]);
        byte sequence = 1;
        for (int at = first; at < payload.Length; at += room, sequence = (byte)((sequence + 1) & 0x0F))
        {
            yield return Bytes([(byte)(0x20 | sequence), .. payload.Skip(at).Take(room)]);
        }
    }
}
