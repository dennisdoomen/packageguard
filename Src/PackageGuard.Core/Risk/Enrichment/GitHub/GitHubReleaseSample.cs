namespace PackageGuard.Core.Risk.Enrichment.GitHub;

/// <summary>
/// The parts of a GitHub release that the release cadence, versioning and signing metrics are computed from.
/// </summary>
/// <param name="TagName">The name of the tag the release points at.</param>
/// <param name="Notes">The release notes.</param>
/// <param name="PublishedAt">The moment the release was published, or created when it was never published.</param>
/// <param name="IsPrerelease">Indicates whether the release is marked as a prerelease.</param>
/// <param name="IsImmutable">Indicates whether the release is immutable, if GitHub reported it.</param>
internal sealed record GitHubReleaseSample(
    string? TagName,
    string? Notes,
    DateTimeOffset? PublishedAt,
    bool IsPrerelease,
    bool? IsImmutable);
