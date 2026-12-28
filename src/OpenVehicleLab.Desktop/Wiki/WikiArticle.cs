using System.Collections.Immutable;

namespace OpenVehicleLab.Desktop.Wiki;

/// <summary>What the reading pane shows.</summary>
/// <param name="Safety">Warnings of the checks, each once, shown in their own box.</param>
/// <param name="Footer">Where the words come from and how far they can be trusted.</param>
/// <param name="PlotSignalIds">The related values that the open recording can replay.</param>
public sealed record WikiArticle(
    string Title, string Subtitle, ImmutableArray<WikiArticleSection> Sections, ImmutableArray<string> Safety, string Footer,
    ImmutableArray<string> PlotSignalIds);
