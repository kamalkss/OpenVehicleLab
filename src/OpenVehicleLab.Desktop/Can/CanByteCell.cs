using System.Globalization;

namespace OpenVehicleLab.Desktop.Can;

/// <summary>One data byte with its change. The change is always a symbol and words, never only a colour.</summary>
/// <param name="Position">Place in the frame, counting from 1 as in SavvyCAN files.</param>
public sealed record CanByteCell(int Position, byte Value, CanByteChange Change)
{
    public string Hex => Value.ToString("X2", CultureInfo.InvariantCulture);

    public string Text => Hex + Change switch
    {
        CanByteChange.Increased => "▲",
        CanByteChange.Decreased => "▼",
        CanByteChange.Added => "+",
        _ => string.Empty,
    };

    public string AccessibleName => string.Create(CultureInfo.InvariantCulture, $"byte {Position}: {Hex}, ") + Change switch
    {
        CanByteChange.Unchanged => "unchanged",
        CanByteChange.Increased => "higher than before",
        CanByteChange.Decreased => "lower than before",
        CanByteChange.Added => "not in the frame before",
        _ => "first frame",
    };
}
