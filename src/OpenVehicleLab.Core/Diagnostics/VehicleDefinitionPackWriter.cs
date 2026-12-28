using System.Globalization;
using System.Text;
using System.Text.Json;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>Writes a definition pack as the JSON that <see cref="VehicleDefinitionLoader"/> reads.</summary>
public static class VehicleDefinitionPackWriter
{
    public static string Write(VehicleDefinitionPack pack)
    {
        ArgumentNullException.ThrowIfNull(pack);
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
        {
            json.WriteStartObject();
            json.WriteString("formatVersion", pack.FormatVersion);
            json.WriteString("definitionId", pack.DefinitionId);
            json.WriteString("definitionVersion", pack.DefinitionVersion);
            Optional(json, "manufacturer", pack.Manufacturer);
            Optional(json, "model", pack.Model);
            Optional(json, "generation", pack.Generation);
            Optional(json, "modelYearMin", pack.ModelYearMin);
            Optional(json, "modelYearMax", pack.ModelYearMax);
            Optional(json, "market", pack.Market);
            Optional(json, "engine", pack.Engine);
            Optional(json, "ecuIdentity", pack.EcuIdentity);
            Optional(json, "calibrationRestriction", pack.CalibrationRestriction);
            Optional(json, "diagnosticProtocol", pack.DiagnosticProtocol);
            json.WriteString("verificationStatus", pack.VerificationStatus.ToString());
            Optional(json, "licenseNotice", pack.LicenseNotice);
            json.WriteStartArray("signals");
            foreach (VehicleSignalDefinition signal in pack.Signals)
            {
                Signal(json, signal);
            }

            json.WriteEndArray();
            json.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    private static void Signal(Utf8JsonWriter json, VehicleSignalDefinition signal)
    {
        json.WriteStartObject();
        json.WriteString("signalId", signal.SignalId);
        json.WriteString("displayName", signal.DisplayName);
        json.WriteString("vehicleSystem", signal.VehicleSystem);
        json.WriteNumber("serviceId", signal.ServiceId);
        json.WriteNumber("dataIdentifier", signal.DataIdentifier);
        json.WriteNumber("expectedMinPayloadBytes", signal.ExpectedMinPayloadBytes);
        json.WriteNumber("byteOffset", signal.ByteOffset);
        json.WriteNumber("byteLength", signal.ByteLength);
        Optional(json, "bitOffset", signal.BitOffset);
        Optional(json, "bitLength", signal.BitLength);
        json.WriteBoolean("isSigned", signal.IsSigned);
        json.WriteString("byteOrder", signal.ByteOrder.ToString());
        json.WriteNumber("scale", signal.Scale);
        json.WriteNumber("offset", signal.Offset);
        json.WriteString("unit", signal.Unit);
        json.WriteString("sourceReference", signal.SourceReference);
        json.WriteString("verificationStatus", signal.VerificationStatus.ToString());
        Optional(json, "level", signal.Level);
        Optional(json, "verificationState", signal.VerificationState?.ToString());
        Optional(json, "sourceTier", signal.SourceTier);
        Optional(json, "licenseNotice", signal.LicenseNotice);
        Optional(json, "dualAnchorReferenceSignal", signal.DualAnchorReferenceSignal);
        Optional(json, "dataLength", signal.DataLength);
        Optional(json, "txCanId", signal.TxCanId);
        Optional(json, "rxCanId", signal.RxCanId);
        Optional(json, "extendedAddress", signal.ExtendedAddress?.ToString("X2", CultureInfo.InvariantCulture));
        Optional(json, "testerAddress", signal.TesterAddress?.ToString("X2", CultureInfo.InvariantCulture));
        Examples(json, signal);
        json.WriteEndObject();
    }

    private static void Examples(Utf8JsonWriter json, VehicleSignalDefinition signal)
    {
        if (signal.ExpectedExamples.IsDefaultOrEmpty)
        {
            return;
        }

        json.WriteStartArray("expectedExamples");
        foreach (VehicleSignalExample example in signal.ExpectedExamples)
        {
            json.WriteStartObject();
            json.WriteString("responseHex", example.ResponseHex);
            json.WriteNumber("expectedValue", example.ExpectedValue);
            Optional(json, "note", example.Note);
            json.WriteEndObject();
        }

        json.WriteEndArray();
    }

    private static void Optional(Utf8JsonWriter json, string name, string? value)
    {
        if (value is not null)
        {
            json.WriteString(name, value);
        }
    }

    private static void Optional(Utf8JsonWriter json, string name, int? value)
    {
        if (value is { } number)
        {
            json.WriteNumber(name, number);
        }
    }
}
