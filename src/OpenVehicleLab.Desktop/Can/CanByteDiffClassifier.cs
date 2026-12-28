using System.Collections.Immutable;

namespace OpenVehicleLab.Desktop.Can;

/// <summary>Compares the data bytes of two frames, each byte as an unsigned number. The same input always gives the same answer.</summary>
public static class CanByteDiffClassifier
{
    /// <param name="hasPrevious">False for the first frame. An earlier frame without data is not the same as no earlier frame.</param>
    public static ImmutableArray<CanByteCell> Classify(ReadOnlySpan<byte> previous, ReadOnlySpan<byte> current, bool hasPrevious)
    {
        var cells = ImmutableArray.CreateBuilder<CanByteCell>(current.Length);
        for (int i = 0; i < current.Length; i++)
        {
            CanByteChange change = !hasPrevious ? CanByteChange.First
                : i >= previous.Length ? CanByteChange.Added
                : current[i] > previous[i] ? CanByteChange.Increased
                : current[i] < previous[i] ? CanByteChange.Decreased
                : CanByteChange.Unchanged;
            cells.Add(new CanByteCell(i + 1, current[i], change));
        }

        return cells.MoveToImmutable();
    }
}
