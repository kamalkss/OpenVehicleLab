using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Time;

namespace OpenVehicleLab.Core.Export;

/// <summary>Writes the frames of one clock as SavvyCAN rows.</summary>
internal sealed class SavvyCanSegmentWriter : IDisposable
{
    private const int FlushSize = 65_536;
    private const int DataColumns = 8;

    private readonly ClockSegment _clock;
    private readonly string _fileName;
    private readonly FileStream _file;
    private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    private readonly StringBuilder _rows = new(FlushSize + 256);
    private long _frameCount;
    private bool _rounded;

    public SavvyCanSegmentWriter(string directory, ClockSegment clock)
    {
        _clock = clock;
        _fileName = string.Create(CultureInfo.InvariantCulture, $"can-clock-{clock.SegmentId}.csv");
        _file = new FileStream(Path.Combine(directory, _fileName), FileMode.CreateNew, FileAccess.Write, FileShare.None, 1);
        _rows.Append(SavvyCanCsvExporter.HeaderLine).Append('\n');
    }

    public void Write(long ticks, CanRawEnvelopeV1 frame)
    {
        // SavvyCAN invents a time for any number shorter than four digits, so small ones get leading zeros.
        _rows.Append(CultureInfo.InvariantCulture, $"{Microseconds(ticks):D4},{frame.CanId:X8},{(frame.IsExtended ? "true" : "false")},Rx,{frame.BusId},{frame.Dlc}");
        for (int i = 0; i < DataColumns; i++)
        {
            _rows.Append(',');
            if (i < frame.Data.Length)
            {
                _rows.Append(frame.Data[i].ToString("X2", CultureInfo.InvariantCulture));
            }
        }

        _rows.Append('\n');
        _frameCount++;
        if (_rows.Length >= FlushSize)
        {
            Flush();
        }
    }

    public SavvyCanExportFile Complete()
    {
        Flush();
        _file.Flush();
        return new SavvyCanExportFile(
            _fileName,
            _clock.SegmentId,
            _clock.ClockKind,
            _clock.TickFrequencyHz,
            _clock.ResolutionTicks,
            _frameCount,
            _rounded,
            "sha256:" + Convert.ToHexStringLower(_hash.GetHashAndReset()));
    }

    public void Dispose()
    {
        _file.Dispose();
        _hash.Dispose();
    }

    private long Microseconds(long ticks)
    {
        (Int128 whole, Int128 rest) = Int128.DivRem((Int128)ticks * 1_000_000, _clock.TickFrequencyHz);
        if (ticks < 0 || whole > long.MaxValue)
        {
            throw new InvalidDataException($"The recorded time {ticks} of clock {_clock.SegmentId} cannot be written as microseconds.");
        }

        _rounded |= rest != 0;
        return (long)whole;
    }

    private void Flush()
    {
        byte[] bytes = Encoding.ASCII.GetBytes(_rows.ToString());
        _hash.AppendData(bytes);
        _file.Write(bytes);
        _rows.Clear();
    }
}
