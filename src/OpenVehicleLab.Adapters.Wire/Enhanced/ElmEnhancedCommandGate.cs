using System.Globalization;
using System.Text;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.Enhanced;

namespace OpenVehicleLab.Adapters.Wire.Enhanced;

/// <summary>
/// The last check before any text leaves for an ELM adapter on a link that reads other modules (gate G4). It follows
/// what it has let through, so a read passes only while the adapter is pointed at one allowed module: with no module
/// set, an ELM327 asks all of them on 7DF. <see cref="ApprovedCommandGate"/> stays the check for every other link.
/// </summary>
internal sealed class ElmEnhancedCommandGate(Func<DateTimeOffset> clock, DateTimeOffset deadline)
{
    private const int MaxCommandLength = 16;
    private const string Gateway = "750";

    private static readonly string[] Setup = ["ATZ", "ATE0", "ATL0", "ATS0", "ATH1", "ATAL", "ATCAF1", "ATRV"];

    private State _state;

    /// <summary>The bytes to send for one allowed command, given with its single trailing carriage return.</summary>
    /// <exception cref="InvalidOperationException">The text is not allowed now. Nothing about the link changes.</exception>
    /// <exception cref="IOException">The permitted time has ended.</exception>
    public byte[] Encode(string commandWithTerminator)
    {
        ArgumentNullException.ThrowIfNull(commandWithTerminator);
        string command = commandWithTerminator.EndsWith('\r') ? commandWithTerminator[..^1] : string.Empty;

        // Printable characters only: a hidden line break would be a second command.
        if (command.Length is 0 or > MaxCommandLength || command.AsSpan().ContainsAnyExceptInRange(' ', '~')
            || Next(command) is not { } next)
        {
            throw new InvalidOperationException("Only approved reads of one allowed module may be sent on this link.");
        }

        if (clock() >= deadline)
        {
            throw new IOException("The permitted connection time has ended.");
        }

        _state = next;
        return Encoding.ASCII.GetBytes(commandWithTerminator);
    }

    /// <summary>Where the adapter is pointed once this command has run, or null when it may not be sent.</summary>
    private State? Next(string command)
    {
        State now = _state;
        if (command == "ATZ")
        {
            return default(State);
        }

        if (Setup.Contains(command, StringComparer.Ordinal) || (command is ['A', 'T', 'S', 'T', var a, var b] && IsHex(a) && IsHex(b)))
        {
            return now;
        }

        // A protocol change keeps the extra address byte, as the adapter does.
        if (command is "ATSP6" or "ATSP7" or "ATSP8" or "ATSP9")
        {
            return new State(command[^1], false, null, null, now.Extended);
        }

        if (command == "ATCEA")
        {
            return now with { Extended = null };
        }

        if (command is ['A', 'T', 'C', 'E', 'A', ' ', var high, var low])
        {
            return IsHex(high) && IsHex(low) && now.Tx == Gateway
                ? now with { Extended = byte.Parse(command[6..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture) }
                : null;
        }

        if (command == "ATCP 18")
        {
            return now.Is29Bit ? now with { Priority = true } : null;
        }

        if (command.StartsWith("ATSH ", StringComparison.Ordinal))
        {
            return Header(command[5..]);
        }

        if (command.StartsWith("ATCRA ", StringComparison.Ordinal))
        {
            return now.Tx is { } asked && (command[6..] == ReplyId(asked) || command[6..] == BrandSafeModuleCatalog.UnusualReply(asked))
                ? now with { Rx = command[6..] }
                : null;
        }

        return IsRead(command) ? now : null;
    }

    private State? Header(string text)
    {
        State now = _state;
        string? tx = text.Length switch
        {
            3 when now.Is11Bit && text.All(IsHex) => text,
            6 when now.Is29Bit && now.Priority && text.All(IsHex) && text.StartsWith("DA", StringComparison.Ordinal) => "18" + text,
            _ => null,
        };
        if (tx is null || (now.Extended is not null && tx != Gateway)
            || EnhancedReadGuard.AddressProblem(new EnhancedTarget(tx, ReplyId(tx))) is not null)
        {
            return null;
        }

        return now with { Tx = tx, Rx = null };
    }

    private bool IsRead(string command)
    {
        State now = _state;
        if (now is not { Tx: { } tx, Rx: { } rx } || command.Length % 2 != 0 || !command.All(IsHex))
        {
            return false;
        }

        var target = new EnhancedTarget(tx, rx, now.Extended);
        byte[] request = Convert.FromHexString(command);
        return EnhancedReadGuard.Refusal(target, request) is null || EnhancedReadGuard.IsStandardRead(target, request);
    }

    private static string ReplyId(string tx) => tx.Length == 3
        ? (uint.Parse(tx, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture) + 8).ToString("X3", CultureInfo.InvariantCulture)
        : $"18DA{tx[6..8]}{tx[4..6]}";

    private static bool IsHex(char c) => c is (>= '0' and <= '9') or (>= 'A' and <= 'F');

    private readonly record struct State(char Protocol, bool Priority, string? Tx, string? Rx, byte? Extended)
    {
        public bool Is11Bit => Protocol is '6' or '8';

        public bool Is29Bit => Protocol is '7' or '9';
    }
}
