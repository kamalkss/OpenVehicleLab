using System.Collections.Immutable;

namespace OpenVehicleLab.Desktop.Wiki;

/// <summary>A heading of an article with its paragraphs.</summary>
public sealed record WikiArticleSection(string Heading, ImmutableArray<string> Lines);
