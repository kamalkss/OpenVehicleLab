using System.Collections.Immutable;

namespace OpenVehicleLab.Adapters.Wire.Enhanced;

/// <param name="Payload">The application payload, empty unless <paramref name="Kind"/> is an answer.</param>
internal readonly record struct ElmEnhancedReply(ElmEnhancedReplyKind Kind, ImmutableArray<byte> Payload)
{
    public static ElmEnhancedReply Without(ElmEnhancedReplyKind kind) => new(kind, []);
}
