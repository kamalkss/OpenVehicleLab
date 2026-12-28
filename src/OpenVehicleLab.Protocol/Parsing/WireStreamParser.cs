using OpenVehicleLab.Protocol.Framing;

namespace OpenVehicleLab.Protocol.Parsing;

/// <summary>
/// Bounded, stateful incremental OVL-WIRE-1 stream parser.
/// Retains at most one fixed 551-byte COBS frame buffer plus scalar counters;
/// oversized frames enter a bounded discard/resynchronization state without growing memory.
/// </summary>
public sealed class WireStreamParser
{
    private readonly byte[] _cobsBuffer = new byte[WireConstants.MaxCobsEncodedBytes];
    private readonly byte _maxSupportedMinor;
    private int _bufferedLength;
    private bool _discardingOversize;

    public WireStreamParser() : this(WireConstants.ProtocolMinor)
    {
    }

    public WireStreamParser(byte maxSupportedMinor)
    {
        if (maxSupportedMinor > WireConstants.ProtocolMinorV11)
        {
            throw new ArgumentOutOfRangeException(nameof(maxSupportedMinor), maxSupportedMinor, "Unsupported OVL-WIRE-1 minor version limit.");
        }
        _maxSupportedMinor = maxSupportedMinor;
    }

    public bool HasBufferedPartialFrame => _bufferedLength > 0 || _discardingOversize;

    public long ValidFrameCount { get; private set; }

    public long ErrorCount { get; private set; }

    public void Reset()
    {
        _bufferedLength = 0;
        _discardingOversize = false;
        ValidFrameCount = 0;
        ErrorCount = 0;
    }

    /// <summary>
    /// Feeds a byte fragment of arbitrary size into the parser, invoking <paramref name="onFrame"/>
    /// for each completed frame attempt (valid or error). Empty sync delimiters (0x00) are skipped.
    /// </summary>
    public void Feed(ReadOnlySpan<byte> fragment, Action<WireParseResult> onFrame)
    {
        ArgumentNullException.ThrowIfNull(onFrame);

        foreach (byte b in fragment)
        {
            if (b == WireConstants.FrameDelimiter)
            {
                if (_discardingOversize)
                {
                    _discardingOversize = false;
                    _bufferedLength = 0;
                    ErrorCount = checked(ErrorCount + 1);
                    onFrame(new WireParseResult(WireParseStatus.FrameTooLarge, default, null));
                    continue;
                }

                if (_bufferedLength == 0)
                {
                    continue; // Leading or repeated sync delimiter
                }

                int frameLen = _bufferedLength;
                _bufferedLength = 0;
                WireParseResult result = WireFrameCodec.DecodeCobsFrame(_cobsBuffer.AsSpan(0, frameLen), _maxSupportedMinor);
                if (result.Status == WireParseStatus.Ok)
                {
                    ValidFrameCount = checked(ValidFrameCount + 1);
                }
                else
                {
                    ErrorCount = checked(ErrorCount + 1);
                }

                onFrame(result);
                continue;
            }

            if (_discardingOversize)
            {
                continue;
            }

            if (_bufferedLength >= _cobsBuffer.Length)
            {
                _discardingOversize = true;
                _bufferedLength = 0;
                continue;
            }

            _cobsBuffer[_bufferedLength++] = b;
        }
    }

    /// <summary>
    /// Signals end-of-stream. Returns <see langword="false"/> if the stream ended cleanly at a frame boundary
    /// (or if called repeatedly after completion). Returns <see langword="true"/> with a failure result
    /// (<see cref="WireParseStatus.TruncatedFrame"/> or <see cref="WireParseStatus.FrameTooLarge"/>)
    /// when trailing unterminated bytes remained buffered, incrementing <see cref="ErrorCount"/> and clearing state.
    /// </summary>
    public bool CompleteStream(out WireParseResult? result)
    {
        if (_discardingOversize)
        {
            _discardingOversize = false;
            _bufferedLength = 0;
            ErrorCount = checked(ErrorCount + 1);
            result = new WireParseResult(WireParseStatus.FrameTooLarge, default, null);
            return true;
        }

        if (_bufferedLength > 0)
        {
            _bufferedLength = 0;
            ErrorCount = checked(ErrorCount + 1);
            result = new WireParseResult(WireParseStatus.TruncatedFrame, default, null);
            return true;
        }

        result = null;
        return false;
    }
}
