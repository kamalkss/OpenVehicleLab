using System.Globalization;
using System.Text;

namespace OpenVehicleLab.Core.Diagnostics.Dbc;

/// <summary>Reads one line from left to right, once. It never goes back, so the work grows only with the length of the line.</summary>
internal ref struct DbcLineCursor(string line, int lineNumber)
{
    private const int MaxNameLength = 128;
    private const int MaxTextLength = 1_024;
    private const int MaxQuotedInError = 40;

    private readonly string _line = line;
    private int _position;

    public readonly int LineNumber { get; } = lineNumber;

    public bool AtEnd
    {
        get
        {
            while (_position < _line.Length && _line[_position] is ' ' or '\t')
            {
                _position++;
            }

            return _position == _line.Length;
        }
    }

    public char Next => AtEnd ? '\0' : _line[_position];

    public bool TryTake(char expected)
    {
        if (Next != expected)
        {
            return false;
        }

        _position++;
        return true;
    }

    public void Expect(char expected)
    {
        if (!TryTake(expected))
        {
            throw Error($"Expected '{expected}' but found {Here()}.");
        }
    }

    public void ExpectEnd()
    {
        if (!AtEnd)
        {
            throw Error($"Unexpected {Here()} at the end of the line.");
        }
    }

    public string Name(string what)
    {
        bool any = !AtEnd;  // Moves past the spaces first.
        int start = _position;
        if (any && !char.IsAsciiDigit(_line[_position]))
        {
            while (_position < _line.Length && IsNameCharacter(_line[_position]))
            {
                _position++;
            }
        }

        if (_position == start)
        {
            throw Error($"Expected the {what} name but found {Here()}.");
        }

        return _position - start <= MaxNameLength
            ? _line[start.._position]
            : throw Error($"The {what} name is longer than {MaxNameLength} characters.");
    }

    /// <summary>A whole number without a sign, between <paramref name="minimum"/> and <paramref name="maximum"/>.</summary>
    public uint Whole(string what, uint minimum, uint maximum, string rangeText)
    {
        ReadOnlySpan<char> token = NumberToken(what);
        return uint.TryParse(token, NumberStyles.None, CultureInfo.InvariantCulture, out uint value) && value >= minimum && value <= maximum
            ? value
            : throw Error($"The {what} '{Short(token)}' must be {rangeText}.");
    }

    public Int128 Integer(string what)
    {
        ReadOnlySpan<char> token = NumberToken(what);
        return Int128.TryParse(token, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out Int128 value)
            && value >= long.MinValue && value <= ulong.MaxValue
            ? value
            : throw Error($"The {what} '{Short(token)}' must be a whole number of at most 64 bits.");
    }

    /// <summary>A number used in arithmetic. It is refused when it cannot be held closely enough to give a correct value.</summary>
    public decimal Factor(string what)
    {
        ReadOnlySpan<char> token = NumberToken(what);
        double wanted = Finite(token, what);
        return decimal.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out decimal value)
            && Math.Abs((double)value - wanted) <= Math.Abs(wanted) * 1e-9
            ? value
            : throw Error($"The {what} '{Short(token)}' is too large or too small to calculate with.");
    }

    /// <summary>A range limit. One beyond every value this parser can produce is moved to the largest one, which means the same.</summary>
    public decimal Limit(string what)
    {
        ReadOnlySpan<char> token = NumberToken(what);
        double wanted = Finite(token, what);
        return decimal.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out decimal value) ? value
            : wanted < 0 ? decimal.MinValue : decimal.MaxValue;
    }

    /// <summary>Text between quotation marks. <c>\"</c> stands for a quotation mark inside it.</summary>
    public string Text(string what)
    {
        if (!TryTake('"'))
        {
            throw Error($"Expected the {what} in quotation marks but found {Here()}.");
        }

        var text = new StringBuilder();
        while (_position < _line.Length)
        {
            char c = _line[_position++];
            if (c == '"')
            {
                return text.ToString();
            }

            if (c == '\\' && _position < _line.Length && _line[_position] == '"')
            {
                c = _line[_position++];
            }

            if (char.IsControl(c))
            {
                throw Error($"The {what} contains a control character.");
            }

            if (text.Length == MaxTextLength)
            {
                throw Error($"The {what} is longer than {MaxTextLength} characters.");
            }

            text.Append(c);
        }

        throw Error($"The {what} has no closing quotation mark.");
    }

    public readonly DbcFormatException Error(string message) => new(LineNumber, message);

    public string Here() => AtEnd ? "the end of the line" : $"'{Short(Token())}'";

    private readonly ReadOnlySpan<char> Token()
    {
        ReadOnlySpan<char> rest = _line.AsSpan(_position);
        int end = rest.IndexOfAny(' ', '\t');
        return end < 0 ? rest : rest[..end];
    }

    private ReadOnlySpan<char> NumberToken(string what)
    {
        bool any = !AtEnd;  // Moves past the spaces first.
        int start = _position;
        while (_position < _line.Length && any && (char.IsAsciiDigit(_line[_position]) || _line[_position] is '+' or '-' or '.' or 'e' or 'E'))
        {
            _position++;
        }

        return _position > start
            ? _line.AsSpan(start, _position - start)
            : throw Error($"Expected a number for the {what} but found {Here()}.");
    }

    private readonly double Finite(ReadOnlySpan<char> token, string what) =>
        double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) && double.IsFinite(value)
            ? value
            : throw Error($"The {what} '{Short(token)}' is not a usable number.");

    /// <summary>The file is not trusted, so a message repeats only a short, printable piece of it.</summary>
    private static string Short(ReadOnlySpan<char> token)
    {
        var text = new StringBuilder();
        foreach (char c in token[..Math.Min(token.Length, MaxQuotedInError)])
        {
            text.Append(char.IsAscii(c) && !char.IsControl(c) ? c : '?');
        }

        return token.Length > MaxQuotedInError ? text.Append("...").ToString() : text.ToString();
    }

    private static bool IsNameCharacter(char c) => char.IsAsciiLetterOrDigit(c) || c == '_';
}
