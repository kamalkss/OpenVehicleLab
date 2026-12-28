using OpenVehicleLab.Core.Diagnostics.CarFiles;

namespace OpenVehicleLab.Core.Diagnostics.Wiki;

/// <summary>One thing the search found: a guide, a cited fault code or a sensor. Exactly one of the three is set.</summary>
/// <param name="Score">How much the open recording has to do with it. 0 when nothing.</param>
public sealed record WikiSearchResult(
    string Id, string Title, string Subtitle, int Score, WikiTopic? Topic = null, DiagnosticKnowledgeEntry? Fault = null, SensorInfo? Sensor = null)
{
    public bool IsRelevantToRecording => Score > 0;
}
