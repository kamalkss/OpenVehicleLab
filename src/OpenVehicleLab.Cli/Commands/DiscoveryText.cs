using System.Globalization;
using OpenVehicleLab.Core.Diagnostics.Discovery;

namespace OpenVehicleLab.Cli.Commands;

internal static class DiscoveryText
{
    public const string Warning = "Each row is a guess from how the bytes move, not a known signal. Verify it before using it.";

    public static string CanId(CanSignalCandidate candidate) =>
        "0x" + candidate.CanId.ToString(candidate.IsExtended ? "X8" : "X3", CultureInfo.InvariantCulture);

    public static string Line(CanSignalCandidate c) =>
        Fit($"{CanId(c)}", c.ByteOffset, c.BitLength, c.IsLittleEndian, c.IsSigned, c.ReferenceSignal, c.RSquared, c.Scale, c.Offset, c.PairedSamples, c.Status);

    public static string Line(IsoTpCandidate c) => Fit(
        string.Create(CultureInfo.InvariantCulture, $"{c.Module} {c.Service:X2} {c.Identifier:X4}"),
        c.ByteOffset, c.BitLength, c.IsLittleEndian, c.IsSigned, c.ReferenceSignal, c.RSquared, c.Scale, c.Offset, c.PairedSamples, c.Status);

    private static string Fit(
        string place, int byteOffset, int bitLength, bool littleEndian, bool signed, string reference,
        decimal rSquared, decimal scale, decimal offset, int pairs, string status) => string.Create(CultureInfo.InvariantCulture,
        $"{place}  byte {byteOffset}, {bitLength} bit {(littleEndian ? "little" : "big")} {(signed ? "signed" : "unsigned")}  ~ {reference}  R2={rSquared:0.######}  value = raw * {scale:0.#########} + {offset:0.######}  pairs={pairs}  {status}");
}
