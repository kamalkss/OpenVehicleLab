using System.Text;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// Bounded RFC-4180 streaming CSV reader supporting quoted fields, escaped quotes,
/// UTF-8 BOM handling, configurable delimiters, and cancellation without whole-file allocation.
/// </summary>
public sealed class CsvStreamReader
{
    private readonly TextReader _reader;
    private readonly char _delimiter;
    private readonly int _maxColumns;
    private readonly int _maxFieldChars;
    private bool _eof;
    private bool _firstRecord = true;

    public CsvStreamReader(
        TextReader reader,
        char delimiter = ',',
        int maxColumns = CsvImportLimits.MaxColumns,
        int maxFieldChars = CsvImportLimits.MaxFieldChars)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxColumns);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxFieldChars);
        _reader = reader;
        _delimiter = delimiter;
        _maxColumns = maxColumns;
        _maxFieldChars = maxFieldChars;
    }

    public List<string>? ReadNextRow(CancellationToken cancellationToken = default)
    {
        if (_eof)
        {
            return null;
        }

        cancellationToken.ThrowIfCancellationRequested();
        int firstChar = _reader.Read();
        if (firstChar < 0)
        {
            _eof = true;
            return null;
        }

        if (_firstRecord && firstChar == '\uFEFF')
        {
            firstChar = _reader.Read();
            if (firstChar < 0)
            {
                _eof = true;
                return null;
            }
        }

        _firstRecord = false;
        var row = new List<string>();
        var field = new StringBuilder();
        bool inQuotes = false;
        bool fieldStarted = false;
        int current = firstChar;

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (current < 0)
            {
                if (inQuotes)
                {
                    throw new InvalidDataException("Malformed CSV: unterminated quoted field at end of file.");
                }

                row.Add(field.ToString());
                _eof = true;
                return row;
            }

            char ch = (char)current;
            if (inQuotes)
            {
                if (ch == '"')
                {
                    int next = _reader.Peek();
                    if (next == '"')
                    {
                        _reader.Read();
                        AppendBounded(field, '"');
                    }
                    else
                    {
                        inQuotes = false;
                    }
                }
                else
                {
                    AppendBounded(field, ch);
                }
            }
            else
            {
                if (!fieldStarted && ch == '"')
                {
                    inQuotes = true;
                    fieldStarted = true;
                }
                else if (ch == _delimiter)
                {
                    row.Add(field.ToString());
                    if (row.Count >= _maxColumns)
                    {
                        throw new InvalidDataException($"CSV row exceeds bounded column limit ({_maxColumns}).");
                    }

                    field.Clear();
                    fieldStarted = false;
                }
                else if (ch == '\r')
                {
                    if (_reader.Peek() == '\n')
                    {
                        _reader.Read();
                    }

                    row.Add(field.ToString());
                    return row;
                }
                else if (ch == '\n')
                {
                    row.Add(field.ToString());
                    return row;
                }
                else
                {
                    fieldStarted = true;
                    AppendBounded(field, ch);
                }
            }

            current = _reader.Read();
        }
    }

    private void AppendBounded(StringBuilder sb, char ch)
    {
        if (sb.Length >= _maxFieldChars)
        {
            throw new InvalidDataException($"CSV field exceeds bounded length ({_maxFieldChars} characters).");
        }

        sb.Append(ch);
    }
}
