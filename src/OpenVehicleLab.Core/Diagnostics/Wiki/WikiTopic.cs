using System.Collections.Immutable;

namespace OpenVehicleLab.Core.Diagnostics.Wiki;

/// <summary>
/// One guide, in our own words. It is general workshop guidance: it holds no maker's figures and never says which part is
/// broken.
/// </summary>
public sealed record WikiTopic(
    string TopicId,
    WikiTopicKind Kind,
    string Title,
    string Subtitle,
    string PlainPhysics,
    ImmutableArray<string> WhatMimicsIt,
    ImmutableArray<string> WhatProvesIt,
    ImmutableArray<WikiCheckStep> CheckSteps,
    ImmutableArray<string> RelatedSignalIds,
    ImmutableArray<string> RelatedRuleIds,
    string? RecommendedGuidedTestId,
    string Disclaimer);
