using OpenVehicleLab.Core.Diagnostics.Wiki;

namespace OpenVehicleLab.Desktop.Wiki;

/// <summary>One line of the list beside the article.</summary>
public sealed record WikiSearchHit(string Id, string Title, string Subtitle, bool IsRelevantToRecording, WikiSearchResult Result)
{
    public string Tag => IsRelevantToRecording ? "In this recording" : string.Empty;
}
