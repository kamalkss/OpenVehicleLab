using System.Collections.Immutable;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>SB14 offline model. One application-layer reply from a synthetic responder. Carries no request token.</summary>
internal sealed record SyntheticReply(ResponderId From, ImmutableArray<byte> Payload);
