using System.Collections.Immutable;
using System.Text;

namespace OpenVehicleLab.Core.Evidence;

/// <summary>
/// Owned, defensively copied immutable raw byte payload.
/// Validates maximum length before copying and never exposes a mutable backing array.
/// </summary>
public sealed class OwnedBytes : IEquatable<OwnedBytes>
{
    private readonly ImmutableArray<byte> _bytes;

    private OwnedBytes(string formatId, ImmutableArray<byte> bytes)
    {
        FormatId = formatId;
        _bytes = bytes;
    }

    public string FormatId { get; }
    public int Length => _bytes.Length;

    public ReadOnlySpan<byte> AsSpan() => _bytes.AsSpan();

    public ImmutableArray<byte> Bytes => _bytes;

    public static OwnedBytes CopyFrom(
        string formatId,
        ReadOnlySpan<byte> source,
        int maxBytes = EvidenceLimits.MaxRawPayloadBytes
    )
    {
        string validatedFormat = DomainValidation.ValidateIdentifier(formatId, nameof(formatId));
        ArgumentOutOfRangeException.ThrowIfNegative(maxBytes);
        if (source.Length > maxBytes)
        {
            throw new ArgumentOutOfRangeException(
                nameof(source),
                source.Length,
                $"Raw payload length {source.Length} bytes exceeds limit of {maxBytes} bytes."
            );
        }

        if (source.IsEmpty)
        {
            return new OwnedBytes(validatedFormat, ImmutableArray<byte>.Empty);
        }

        byte[] copy = new byte[source.Length];
        source.CopyTo(copy);
        return new OwnedBytes(
            validatedFormat,
            System.Runtime.InteropServices.ImmutableCollectionsMarshal.AsImmutableArray(copy)
        );
    }

    public static OwnedBytes FromImmutable(
        string formatId,
        ImmutableArray<byte> bytes,
        int maxBytes = EvidenceLimits.MaxRawPayloadBytes
    )
    {
        if (bytes.IsDefault)
        {
            throw new ArgumentException(
                "ImmutableArray<byte> must not be default/uninitialized.",
                nameof(bytes)
            );
        }

        return CopyFrom(formatId, bytes.AsSpan(), maxBytes);
    }

    public bool Equals(OwnedBytes? other)
    {
        if (other is null)
        {
            return false;
        }

        if (ReferenceEquals(this, other))
        {
            return true;
        }

        return string.Equals(FormatId, other.FormatId, StringComparison.Ordinal)
            && _bytes.AsSpan().SequenceEqual(other._bytes.AsSpan());
    }

    public override bool Equals(object? obj) => Equals(obj as OwnedBytes);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(FormatId, StringComparer.Ordinal);
        hash.AddBytes(_bytes.AsSpan());
        return hash.ToHashCode();
    }
}
