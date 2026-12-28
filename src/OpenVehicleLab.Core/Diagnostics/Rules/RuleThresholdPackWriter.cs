using System.Text;
using System.Text.Json;

namespace OpenVehicleLab.Core.Diagnostics.Rules;

/// <summary>
/// Writes limits in the format ovl.rule-thresholds.v1, the same bytes for the same pack on every PC. What it writes is read
/// back with <see cref="RuleThresholdPackLoader"/> first, so a file the app would refuse is never produced.
/// </summary>
public static class RuleThresholdPackWriter
{
    /// <exception cref="InvalidOperationException">The loader would refuse the file. The message gives its reasons.</exception>
    public static string Write(RuleThresholdPack pack)
    {
        ArgumentNullException.ThrowIfNull(pack);
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true, NewLine = "\n" }))
        {
            writer.WriteStartObject();
            writer.WriteString("formatVersion", RuleThresholdPackLoader.FormatVersion);
            writer.WriteStartArray("thresholds");
            foreach (RuleThresholdSpec limit in pack.Thresholds.IsDefault ? [] : pack.Thresholds)
            {
                writer.WriteStartObject();
                writer.WriteString("ruleId", limit.RuleId);
                writer.WriteString("thresholdName", limit.ThresholdName);
                writer.WriteNumber("value", limit.Value);
                writer.WriteString("unit", limit.Unit);
                writer.WriteString("source", limit.Source);
                writer.WriteString("citation", limit.Citation);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        string json = Encoding.UTF8.GetString(buffer.ToArray()) + "\n";
        RuleThresholdPackLoadResult check = RuleThresholdPackLoader.LoadFromJson(json);
        return check.IsValid ? json : throw new InvalidOperationException(string.Join(" ", check.Errors));
    }
}
