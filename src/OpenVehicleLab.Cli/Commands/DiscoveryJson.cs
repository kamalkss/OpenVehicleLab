using System.Text;
using System.Text.Json;
using OpenVehicleLab.Core.Diagnostics.Discovery;

namespace OpenVehicleLab.Cli.Commands;

/// <summary>Discovery candidates as JSON: places and fitted numbers only, never the bytes of a recording.</summary>
internal static class DiscoveryJson
{
    public static string Can(IEnumerable<CanSignalCandidate> candidates) => Write(candidates, static (json, c) =>
    {
        json.WriteString("canId", DiscoveryText.CanId(c));
        Fit(json, c.ByteOffset, c.BitLength, c.IsLittleEndian, c.IsSigned, c.ReferenceSignal, c.RSquared, c.Scale, c.Offset, c.PairedSamples, c.Status);
    });

    public static string IsoTp(IEnumerable<IsoTpCandidate> candidates) => Write(candidates, static (json, c) =>
    {
        json.WriteString("module", c.Module);
        json.WriteNumber("service", c.Service);
        json.WriteNumber("identifier", c.Identifier);
        Fit(json, c.ByteOffset, c.BitLength, c.IsLittleEndian, c.IsSigned, c.ReferenceSignal, c.RSquared, c.Scale, c.Offset, c.PairedSamples, c.Status);
    });

    private static string Write<T>(IEnumerable<T> candidates, Action<Utf8JsonWriter, T> fields)
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
        {
            json.WriteStartObject();
            json.WriteString("warning", DiscoveryText.Warning);
            json.WriteStartArray("candidates");
            foreach (T candidate in candidates)
            {
                json.WriteStartObject();
                fields(json, candidate);
                json.WriteEndObject();
            }

            json.WriteEndArray();
            json.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    private static void Fit(
        Utf8JsonWriter json, int byteOffset, int bitLength, bool littleEndian, bool signed, string reference,
        decimal rSquared, decimal scale, decimal offset, int pairs, string status)
    {
        json.WriteNumber("byteOffset", byteOffset);
        json.WriteNumber("bitLength", bitLength);
        json.WriteString("endianness", littleEndian ? "little" : "big");
        json.WriteBoolean("signed", signed);
        json.WriteString("referenceSignal", reference);
        json.WriteNumber("rSquared", rSquared);
        json.WriteNumber("scale", scale);
        json.WriteNumber("offset", offset);
        json.WriteNumber("pairedSamples", pairs);
        json.WriteString("status", status);
    }
}
