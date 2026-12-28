using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace OpenVehicleLab.Core.Diagnostics.Dbc;

/// <summary>
/// Reads the broadcast definitions (<c>BO_</c>, <c>SG_</c>, <c>VAL_</c>) of a <c>.dbc</c> file. The file is untrusted input:
/// it is bounded, read line by line without regular expressions, and either fully understood or refused with a line number.
/// What is left out on purpose, such as nested multiplexing, is named in the diagnostics.
/// </summary>
public sealed class DbcParser
{
    public const int MaxFileBytes = 2 * 1024 * 1024;
    public const int MaxMessages = 2_048;
    public const int MaxSignals = 16_384;
    public const int MaxValueTables = 4_096;

    private const uint ExtendedMarker = 0x8000_0000;
    private const uint MaxExtendedId = 0x1FFF_FFFF;
    private const uint MaxStandardId = 0x7FF;
    private const string AnyIdText = "a 32-bit number";

    // Tools put signals that belong to no message under this name and number. It is never on the bus.
    private const string PlaceholderName = "VECTOR__INDEPENDENT_SIG_MSG";
    private const uint PlaceholderId = 0xC000_0000;

    // Statements that say nothing about how a value is read. An unknown word is refused instead.
    private static readonly ImmutableHashSet<string> OneLineStatements = ImmutableHashSet.Create(
        StringComparer.Ordinal,
        "VERSION", "BS_", "BU_", "VAL_TABLE_", "BO_TX_BU_", "SIG_GROUP_", "EV_", "ENVVAR_DATA_",
        "SGTYPE_", "SGTYPE_VAL_", "SIG_TYPE_REF_", "SIGTYPE_VALTYPE_", "CAT_DEF_", "CAT_", "FILTER");

    // Free text in these may run over several lines, so a line inside it can look like a definition.
    private static readonly ImmutableHashSet<string> TextStatements = ImmutableHashSet.Create(
        StringComparer.Ordinal,
        "CM_", "BA_", "BA_DEF_", "BA_DEF_DEF_", "BA_DEF_REL_", "BA_REL_", "BA_DEF_DEF_REL_", "BA_DEF_SGTYPE_", "BA_SGTYPE_",
        "BU_SG_REL_", "BU_EV_REL_", "BU_BO_REL_");

    private readonly List<DbcDiagnostic> _diagnostics = [];
    private readonly Dictionary<uint, MessageDraft> _messages = [];
    private readonly Dictionary<(uint Id, string Signal), (int Line, ImmutableDictionary<Int128, string> Labels)> _labels = [];
    private readonly Dictionary<(uint Id, string Signal), int> _floating = [];
    private readonly Dictionary<(uint Id, string Signal), (int Line, string Ranges)> _ranges = [];
    private int _signalCount;
    private int _tableCount;

    private DbcParser()
    {
    }

    /// <summary>Reads at most <see cref="MaxFileBytes"/> from <paramref name="filePath"/>. Only the file name is kept, never the folder.</summary>
    public static DbcParseResult LoadFromFile(string filePath, string? licenseNotice = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        string name = Path.GetFileName(filePath);
        try
        {
            // The size on disk can change while reading, so the bytes themselves are counted.
            using FileStream file = File.OpenRead(filePath);
            byte[] buffer = new byte[MaxFileBytes + 1];
            int read = file.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
            return Parse(buffer.AsSpan(0, read), name, licenseNotice);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return Refused(0, $"'{name}' could not be opened.");
        }
    }

    /// <param name="sourceName">Short name of the source. A folder in front of it is dropped.</param>
    /// <param name="licenseNotice">Licence of the file, or null when it is not known.</param>
    public static DbcParseResult Parse(ReadOnlySpan<byte> fileBytes, string sourceName, string? licenseNotice = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceName);
        if (fileBytes.Length > MaxFileBytes)
        {
            return Refused(0, $"The file is larger than {MaxFileBytes} bytes.");
        }

        var parser = new DbcParser();
        try
        {
            ImmutableArray<DbcMessage> messages = parser.Read(parser.Decode(fileBytes));
            var database = new DbcDatabase(
                sourceName[(sourceName.LastIndexOfAny(['/', '\\']) + 1)..],
                Convert.ToHexStringLower(SHA256.HashData(fileBytes)),
                licenseNotice,
                messages);
            return new DbcParseResult(database, [.. parser._diagnostics.OrderBy(static d => d.LineNumber)]);
        }
        catch (DbcFormatException ex)
        {
            return Refused(ex.LineNumber, ex.Message);
        }
    }

    private static DbcParseResult Refused(int line, string message) =>
        new(null, [new DbcDiagnostic(DbcDiagnosticSeverity.Error, line, message)]);

    private void Warn(int line, string message) => _diagnostics.Add(new DbcDiagnostic(DbcDiagnosticSeverity.Warning, line, message));

    private string Decode(ReadOnlySpan<byte> bytes)
    {
        ReadOnlySpan<byte> mark = [0xEF, 0xBB, 0xBF];
        if (bytes.StartsWith(mark))
        {
            bytes = bytes[mark.Length..];
        }

        try
        {
            return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            Warn(0, "The file is not UTF-8 text, so it was read as Latin-1. Check units and labels with special characters.");
            return Encoding.Latin1.GetString(bytes);
        }
    }

    private ImmutableArray<DbcMessage> Read(string text)
    {
        MessageDraft? current = null;
        bool inNewSymbols = false;
        int lineNumber = 0;
        using var reader = new StringReader(text);
        while (reader.ReadLine() is { } line)
        {
            lineNumber++;
            var cursor = new DbcLineCursor(line, lineNumber);
            if (cursor.AtEnd)
            {
                continue;
            }

            string keyword = char.IsAsciiLetter(cursor.Next) ? cursor.Name("statement") : throw cursor.Error($"The text {cursor.Here()} is not recognised.");
            if (inNewSymbols && cursor.AtEnd)
            {
                continue;  // The NS_ section only lists words, and those words are also the names of statements.
            }

            inNewSymbols = false;
            if (keyword == "SG_")
            {
                ReadSignal(ref cursor, current ?? throw cursor.Error("A signal (SG_) must follow a message (BO_)."));
                continue;
            }

            current = null;
            switch (keyword)
            {
                case "BO_":
                    current = ReadMessage(ref cursor);
                    break;
                case "VAL_":
                    ReadLabels(ref cursor, line);
                    break;
                case "SG_MUL_VAL_":
                    ReadSwitchRanges(ref cursor, line);
                    break;
                case "SIG_VALTYPE_":
                    ReadValueType(ref cursor);
                    break;
                case "NS_":
                    cursor.Expect(':');
                    inNewSymbols = true;
                    break;
                default:
                    if (TextStatements.Contains(keyword))
                    {
                        SkipText(reader, line, ref lineNumber);
                    }
                    else if (!OneLineStatements.Contains(keyword))
                    {
                        throw cursor.Error($"The statement '{(keyword.Length > 40 ? keyword[..40] + "..." : keyword)}' is not recognised.");
                    }
                    else if (LeavesTextOpen(line, false))
                    {
                        throw cursor.Error("A quotation mark is not closed on this line.");
                    }

                    break;
            }
        }

        return Finish();
    }

    /// <summary>Skips a statement whose text may run over several lines. It must end with ';', or definitions could vanish inside it.</summary>
    private static void SkipText(StringReader reader, string line, ref int lineNumber)
    {
        int first = lineNumber;
        bool open = LeavesTextOpen(line, false);
        while (open)
        {
            line = reader.ReadLine() ?? throw new DbcFormatException(first, "A quotation mark is never closed.");
            lineNumber++;
            open = LeavesTextOpen(line, true);
        }

        if (!line.AsSpan().TrimEnd().EndsWith(";", StringComparison.Ordinal))
        {
            throw new DbcFormatException(first, "The statement does not end with ';'.");
        }
    }

    private static bool LeavesTextOpen(string line, bool open)
    {
        for (int i = 0; i < line.Length; i++)
        {
            if (line[i] == '"')
            {
                open = !open;
            }
            else if (open && line[i] == '\\' && i + 1 < line.Length && line[i + 1] == '"')
            {
                i++;
            }
        }

        return open;
    }

    private MessageDraft ReadMessage(ref DbcLineCursor cursor)
    {
        uint id = cursor.Whole("message number", 0, uint.MaxValue, AnyIdText);
        string name = cursor.Name("message");
        cursor.Expect(':');
        int dlc = (int)cursor.Whole("data length", 0, CanFdRawEnvelopeV1.MaxDataLength, "0 to 64 bytes");
        string sender = cursor.Name("sender");
        cursor.ExpectEnd();

        bool placeholder = id == PlaceholderId && name == PlaceholderName;
        bool extended = (id & ExtendedMarker) != 0;
        uint canId = id & ~ExtendedMarker;
        if (!placeholder && canId > (extended ? MaxExtendedId : MaxStandardId))
        {
            throw cursor.Error($"The message number {id} does not fit in {(extended ? "a 29-bit" : "an 11-bit")} identifier.");
        }

        if (_messages.Count == MaxMessages)
        {
            throw cursor.Error($"The file has more than {MaxMessages} messages.");
        }

        var draft = new MessageDraft(canId, extended, name, dlc, sender, placeholder);
        if (!_messages.TryAdd(id, draft))
        {
            throw cursor.Error($"The message number {id} is defined twice.");
        }

        if (placeholder)
        {
            Warn(cursor.LineNumber, $"{PlaceholderName} and its signals were left out: they belong to no message.");
        }

        return draft;
    }

    private void ReadSignal(ref DbcLineCursor cursor, MessageDraft message)
    {
        string name = cursor.Name("signal");
        bool isSwitch = false;
        bool nested = false;
        uint? page = null;
        if (char.IsAsciiLetter(cursor.Next))
        {
            string found = cursor.Here();
            string mark = cursor.Name("signal");
            if (!IsMultiplexMark(mark))
            {
                throw cursor.Error($"Expected ':' after the signal name but found {found}.");
            }

            isSwitch = mark == "M";
            nested = !isSwitch && mark.EndsWith('M');
            if (!isSwitch && !nested)
            {
                page = uint.TryParse(mark.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out uint number)
                    ? number
                    : throw cursor.Error("The multiplex number is too large.");
            }
        }

        cursor.Expect(':');
        int start = (int)cursor.Whole("start bit", 0, 511, "a bit number from 0 to 511");
        cursor.Expect('|');
        int length = (int)cursor.Whole("signal length", 1, 64, "1 to 64 bits");
        cursor.Expect('@');
        VehicleSignalByteOrder order = cursor.TryTake('1') ? VehicleSignalByteOrder.LittleEndian
            : cursor.TryTake('0') ? VehicleSignalByteOrder.BigEndian
            : throw cursor.Error($"The byte order must be 0 or 1 but is {cursor.Here()}.");
        bool signed = cursor.TryTake('-') || (cursor.TryTake('+') ? false
            : throw cursor.Error($"The sign must be '+' or '-' but is {cursor.Here()}."));
        cursor.Expect('(');
        decimal scale = cursor.Factor("scale");
        cursor.Expect(',');
        decimal offset = cursor.Factor("offset");
        cursor.Expect(')');
        cursor.Expect('[');
        decimal minimum = cursor.Limit("minimum");
        cursor.Expect('|');
        decimal maximum = cursor.Limit("maximum");
        cursor.Expect(']');
        string unit = cursor.Text("unit");
        while (!cursor.AtEnd)
        {
            _ = cursor.TryTake(',') ? "" : cursor.Name("receiver");
        }

        if (scale == 0m)
        {
            throw cursor.Error("The scale is zero, so every value would be the same.");
        }

        if (minimum > maximum)
        {
            throw cursor.Error("The minimum is above the maximum.");
        }

        if (++_signalCount > MaxSignals)
        {
            throw cursor.Error($"The file has more than {MaxSignals} signals.");
        }

        if (!message.SignalNames.Add(name))
        {
            throw cursor.Error($"The signal '{name}' is defined twice in message '{message.Name}'.");
        }

        if (message.IsPlaceholder)
        {
            return;
        }

        if (DbcBitExtractor.EndPosition(order, start, length) > message.Dlc * 8)
        {
            throw cursor.Error($"The signal '{name}' reaches past the end of its {message.Dlc}-byte message.");
        }

        if (nested)
        {
            // A switch inside a page needs the extended form, which is not read. Left out, it can give no wrong value.
            Warn(cursor.LineNumber, $"The nested multiplexed signal '{name}' in message '{message.Name}' is not supported and was left out.");
            return;
        }

        if (isSwitch)
        {
            if (signed)
            {
                throw cursor.Error($"The multiplex switch '{name}' must be unsigned.");
            }

            if (message.HasSwitch)
            {
                throw cursor.Error($"Message '{message.Name}' has a second multiplex switch.");
            }

            message.HasSwitch = true;
        }
        else if (page is not null)
        {
            message.FirstPagedLine ??= cursor.LineNumber;
        }

        if (!message.TakeBits(page, order, start, length))
        {
            throw cursor.Error($"The signal '{name}' overlaps another signal in message '{message.Name}'.");
        }

        message.Signals.Add(new DbcSignal(name, start, length, order, signed, scale, offset, minimum, maximum, unit, ImmutableDictionary<Int128, string>.Empty)
        {
            IsMultiplexor = isSwitch,
            MultiplexValue = page,
        });
    }

    /// <summary><c>M</c>, <c>m3</c> or <c>m3M</c>.</summary>
    private static bool IsMultiplexMark(string mark)
    {
        if (mark == "M")
        {
            return true;
        }

        ReadOnlySpan<char> number = mark.AsSpan(1);
        number = number.EndsWith("M", StringComparison.Ordinal) ? number[..^1] : number;
        return mark[0] == 'm' && number.Length > 0 && !number.ContainsAnyExceptInRange('0', '9');
    }

    /// <summary><c>SG_MUL_VAL_ id signal switch 3-3, 5-9;</c>, the extended form. Only the signal and its ranges are kept.</summary>
    private void ReadSwitchRanges(ref DbcLineCursor cursor, string line)
    {
        uint id = cursor.Whole("message number", 0, uint.MaxValue, AnyIdText);
        string signal = cursor.Name("signal");
        _ = cursor.Name("switch");
        int semicolon = line.LastIndexOf(';');
        if (semicolon < 0)
        {
            throw cursor.Error("The statement does not end with ';'.");
        }

        ReadOnlySpan<char> tail = line.AsSpan(0, semicolon).TrimEnd();
        int from = tail.LastIndexOfAny(' ', '\t');
        _ranges[(id, signal)] = (cursor.LineNumber, tail[(from + 1)..].ToString());
    }

    private void ReadLabels(ref DbcLineCursor cursor, string line)
    {
        if (++_tableCount > MaxValueTables)
        {
            throw cursor.Error($"The file has more than {MaxValueTables} label tables (VAL_).");
        }

        if (!cursor.AtEnd && !char.IsAsciiDigit(cursor.Next))
        {
            string owner = cursor.Name("label table");
            if (LeavesTextOpen(line, false))
            {
                throw cursor.Error("A quotation mark is not closed on this line.");
            }

            Warn(cursor.LineNumber, $"The labels for '{owner}' were left out: they belong to no signal.");
            return;
        }

        uint id = cursor.Whole("message number", 0, uint.MaxValue, AnyIdText);
        string signal = cursor.Name("signal");
        var labels = ImmutableDictionary.CreateBuilder<Int128, string>();
        while (!cursor.TryTake(';'))
        {
            if (cursor.AtEnd)
            {
                throw cursor.Error("The label table does not end with ';'.");
            }

            Int128 value = cursor.Integer("label value");
            string label = cursor.Text("label");
            if (!labels.TryAdd(value, label) && labels[value] != label)
            {
                throw cursor.Error($"The value {value} has a label twice.");
            }
        }

        cursor.ExpectEnd();
        if (!_labels.TryAdd((id, signal), (cursor.LineNumber, labels.ToImmutable())))
        {
            throw cursor.Error($"The signal '{signal}' has a label table twice.");
        }
    }

    /// <summary><c>SIG_VALTYPE_ id signal : type;</c> where type 1 and 2 mean a floating-point number.</summary>
    private void ReadValueType(ref DbcLineCursor cursor)
    {
        uint id = cursor.Whole("message number", 0, uint.MaxValue, AnyIdText);
        string signal = cursor.Name("signal");
        cursor.TryTake(':');
        uint type = cursor.Whole("value type", 0, 3, "0 to 3");
        cursor.Expect(';');
        cursor.ExpectEnd();
        if (type != 0)
        {
            _floating[(id, signal)] = cursor.LineNumber;
        }
    }

    private ImmutableArray<DbcMessage> Finish()
    {
        foreach (((uint id, string name), (int line, _)) in _labels)
        {
            if (!_messages.TryGetValue(id, out MessageDraft? owner) || !owner.SignalNames.Contains(name))
            {
                Warn(line, $"The labels for signal '{name}' in message {id} were left out: the file does not define that signal.");
            }
        }

        var messages = ImmutableArray.CreateBuilder<DbcMessage>(_messages.Count);
        foreach ((uint id, MessageDraft draft) in _messages)
        {
            if (draft.IsPlaceholder)
            {
                continue;
            }

            if (draft.FirstPagedLine is { } pagedLine && !draft.HasSwitch)
            {
                throw new DbcFormatException(pagedLine, $"Message '{draft.Name}' has multiplexed signals but no multiplex switch.");
            }

            bool switchUnread = draft.Signals.Any(s => s.IsMultiplexor && _floating.ContainsKey((id, s.Name)));
            var signals = ImmutableArray.CreateBuilder<DbcSignal>(draft.Signals.Count);
            foreach (DbcSignal signal in draft.Signals)
            {
                // Ranges other than the plain "N-N" of its own mark would make the page number wrong.
                if (signal.MultiplexValue is { } page && _ranges.TryGetValue((id, signal.Name), out var ranges)
                    && ranges.Ranges != string.Create(CultureInfo.InvariantCulture, $"{page}-{page}"))
                {
                    Warn(ranges.Line, $"The multiplexed signal '{signal.Name}' in message '{draft.Name}' uses a range of switch values and was left out.");
                    continue;
                }

                if (signal.MultiplexValue is not null && switchUnread)
                {
                    Warn(0, $"The multiplexed signal '{signal.Name}' in message '{draft.Name}' was left out: its switch could not be read.");
                    continue;
                }

                if (_floating.TryGetValue((id, signal.Name), out int line))
                {
                    Warn(line, $"The floating-point signal '{signal.Name}' in message '{draft.Name}' is not supported and was left out.");
                    continue;
                }

                signals.Add(_labels.TryGetValue((id, signal.Name), out var table) ? signal with { ValueLabels = table.Labels } : signal);
            }

            messages.Add(new DbcMessage(draft.CanId, draft.IsExtended, draft.Name, draft.Dlc, draft.Sender, signals.ToImmutable()));
        }

        return messages.Count > 0 ? messages.ToImmutable() : throw new DbcFormatException(0, "The file defines no message (BO_).");
    }

    private sealed class MessageDraft(uint canId, bool isExtended, string name, int dlc, string sender, bool isPlaceholder)
    {
        public uint CanId { get; } = canId;
        public bool IsExtended { get; } = isExtended;
        public string Name { get; } = name;
        public int Dlc { get; } = dlc;
        public string Sender { get; } = sender;
        public bool IsPlaceholder { get; } = isPlaceholder;
        public HashSet<string> SignalNames { get; } = new(StringComparer.Ordinal);
        public List<DbcSignal> Signals { get; } = [];
        public bool HasSwitch { get; set; }
        public int? FirstPagedLine { get; set; }

        private readonly HashSet<int> _always = [];
        private readonly HashSet<int> _paged = [];
        private readonly HashSet<(uint Page, int Bit)> _pages = [];

        /// <summary>Claims the bits of a signal. False when a signal that can be in the same frame already has one of them.</summary>
        public bool TakeBits(uint? page, VehicleSignalByteOrder order, int start, int length)
        {
            for (int i = 0; i < length; i++)
            {
                int bit = DbcBitExtractor.BitPosition(order, start, i);
                if (_always.Contains(bit) || (page is { } number ? !_pages.Add((number, bit)) : _paged.Contains(bit)))
                {
                    return false;
                }

                (page is null ? _always : _paged).Add(bit);
            }

            return true;
        }
    }
}
