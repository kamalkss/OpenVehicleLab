namespace OpenVehicleLab.Core.Diagnostics.Schematics;

/// <summary>What belongs to one part, before a recording is looked at.</summary>
/// <param name="Column">Place in the grid of the picture, counted from 0.</param>
/// <param name="Row">As <paramref name="Column"/>, downwards.</param>
internal sealed record SchematicPart(string NodeId, string Title, string Subtitle, int Column, int Row, string WikiTopicId)
{
    public string[] Signals { get; init; } = [];

    /// <summary>Signals shown on this part that other parts are judged against too, so a finding never lands through them.</summary>
    public string[] SharedSignals { get; init; } = [];

    /// <summary>Monitor ids of Service 06 whose tests are about this part.</summary>
    public byte[] Monitors { get; init; } = [];

    public string[] Rules { get; init; } = [];

    /// <summary>Fault codes about this part, each one code or a range such as "P0100-P0104".</summary>
    public string[] Codes { get; init; } = [];

    /// <summary>The oxygen sensor of this part, by bank and position.</summary>
    public (byte Bank, byte Sensor)? OxygenSensor { get; init; }

    public bool Covers(string code) => Codes.Any(range => range.Split('-') is [var first, var last]
        ? code.Length == first.Length && string.CompareOrdinal(code, first) >= 0 && string.CompareOrdinal(code, last) <= 0
        : code == range);
}
