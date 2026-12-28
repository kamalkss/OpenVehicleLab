using System.Globalization;
using OpenVehicleLab.Core.Diagnostics.Discovery;

namespace OpenVehicleLab.Desktop.Discovery;

/// <summary>One discovery candidate as a table row: a place and a fitted formula, never recorded bytes.</summary>
/// <param name="CanId">The broadcast ID, or the module that answered a 21 or 22 read.</param>
public sealed record DiscoveryCandidateRow(
    string CanId, string Location, string ReferenceSignal, string RSquared, string Formula, int PairedSamples, string Status)
{
    public static DiscoveryCandidateRow From(CanSignalCandidate c)
    {
        ArgumentNullException.ThrowIfNull(c);
        return new(
            "0x" + c.CanId.ToString(c.IsExtended ? "X8" : "X3", CultureInfo.InvariantCulture),
            Place(c.ByteOffset, c.BitLength, c.IsLittleEndian, c.IsSigned),
            c.ReferenceSignal, Fit(c.RSquared), Line(c.Scale, c.Offset), c.PairedSamples, c.Status);
    }

    public static DiscoveryCandidateRow From(IsoTpCandidate c)
    {
        ArgumentNullException.ThrowIfNull(c);
        return new(
            c.Module,
            string.Create(CultureInfo.InvariantCulture, $"reply {c.Service:X2} {c.Identifier:X4}, {Place(c.ByteOffset, c.BitLength, c.IsLittleEndian, c.IsSigned)}"),
            c.ReferenceSignal, Fit(c.RSquared), Line(c.Scale, c.Offset), c.PairedSamples, c.Status);
    }

    private static string Place(int offset, int bits, bool littleEndian, bool signed) => string.Create(CultureInfo.InvariantCulture,
        $"byte {offset}, {bits} bit{(bits > 8 ? littleEndian ? " little-endian" : " big-endian" : "")}{(signed ? " signed" : "")}");

    private static string Fit(decimal rSquared) => rSquared.ToString("0.######", CultureInfo.InvariantCulture);

    private static string Line(decimal scale, decimal offset) =>
        string.Create(CultureInfo.InvariantCulture, $"raw × {scale:0.#########} + {offset:0.######}");
}
