using System.Text.Json;
using NuGet.Versioning;
using PackageGuard.Core.GitHub;
using static PackageGuard.Core.Common.JsonElementReader;

namespace PackageGuard.Core.Risk.Enrichment.GitHub;

/// <summary>Collects the release cadence, versioning and signing metrics of a repository's GitHub releases.</summary>
internal sealed class GitHubReleaseCollector
{
    /// <summary>
    /// The number of most recent releases the metrics are computed from.
    /// </summary>
    public const int ReleaseSampleSize = 10;

    private readonly GitHubApiClient apiClient;

    /// <summary>Creates a collector that sends its requests through the given client.</summary>
    /// <param name="apiClient">The client to send GitHub API requests through.</param>
    public GitHubReleaseCollector(GitHubApiClient apiClient)
    {
        this.apiClient = apiClient;
    }

    /// <summary>
    /// Reads the releases, from the repository snapshot when there is one, and computes semver/interval/correction
    /// metrics.
    /// </summary>
    public Task<GitHubReleaseData> CollectAsync(GitHubRepositoryContext repository)
    {
        return repository.Snapshot is not null
            ? Task.FromResult(Analyze(repository.Snapshot.Releases))
            : FetchAsync(repository);
    }

    /// <summary>Fetches the releases through REST and computes the metrics.</summary>
    private async Task<GitHubReleaseData> FetchAsync(GitHubRepositoryContext repository)
    {
        try
        {
            using JsonDocument? releaseDoc = await apiClient.GetJsonAsync(
                $"{repository.ApiRoot}/releases?per_page={ReleaseSampleSize}",
                fields: GitHubResponseFields.Of("tag_name", "body", "published_at", "created_at", "prerelease",
                    "target_commitish", "immutable"));
            if (releaseDoc?.RootElement.ValueKind != JsonValueKind.Array)
            {
                return new GitHubReleaseData();
            }

            return Analyze(releaseDoc.RootElement.EnumerateArray().Select(ReadRelease).ToArray());
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException)
        {
            return new GitHubReleaseData();
        }
    }

    /// <summary>Reads a release from the REST API, using its creation date when it was never published.</summary>
    private static GitHubReleaseSample ReadRelease(JsonElement release) => new(
        TryReadString(release, "tag_name"),
        TryReadString(release, "body"),
        TryReadDate(release, "published_at") ?? TryReadDate(release, "created_at"),
        release.TryGetProperty("prerelease", out JsonElement prerelease) && prerelease.ValueKind == JsonValueKind.True,
        TryReadImmutable(release));

    /// <summary>
    /// Reads whether a release is immutable, which is unknown when the response lacks the release's target.
    /// </summary>
    private static bool? TryReadImmutable(JsonElement release)
    {
        if (!release.TryGetProperty("target_commitish", out _))
        {
            return null;
        }

        return release.TryGetProperty("immutable", out JsonElement immutableElement) &&
               immutableElement.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? immutableElement.GetBoolean()
            : null;
    }

    /// <summary>Computes the fraction of consecutive release transitions that were major-version bumps.</summary>
    internal static double? ComputeMajorReleaseRatio(
        IReadOnlyList<(DateTimeOffset PublishedAt, NuGetVersion Version)> releases)
    {
        if (releases.Count < 2)
        {
            return null;
        }

        var orderedReleases = releases
            .OrderBy(release => release.PublishedAt)
            .ToArray();

        int transitionCount = orderedReleases.Length - 1;
        int majorTransitionCount = 0;

        for (int i = 1; i < orderedReleases.Length; i++)
        {
            if (orderedReleases[i].Version.Major > orderedReleases[i - 1].Version.Major)
            {
                majorTransitionCount++;
            }
        }

        return transitionCount > 0 ? majorTransitionCount / (double)transitionCount : null;
    }

    /// <summary>Computes the release metrics from the listed releases.</summary>
    private static GitHubReleaseData Analyze(IReadOnlyList<GitHubReleaseSample> releases)
    {
        bool hasReleaseNotes = releases.Any(release => release.Notes is { Length: >= 80 } notes &&
                                                       !string.IsNullOrWhiteSpace(notes));

        DateTimeOffset? lastReleaseAt = releases
            .Select(release => release.PublishedAt)
            .Where(date => date.HasValue)
            .OrderByDescending(date => date)
            .FirstOrDefault();

        int prereleaseCount = releases.Count(release => release.IsPrerelease);

        List<DateTimeOffset> publishedDates = releases
            .Select(release => release.PublishedAt)
            .Where(date => date.HasValue)
            .Select(date => date!.Value)
            .OrderBy(date => date)
            .ToList();

        (int semVerReleaseCount, List<(DateTimeOffset PublishedAt, NuGetVersion Version)> parsedReleaseVersions) =
            ParseReleaseVersions(releases);

        return new GitHubReleaseData
        {
            LastReleaseAt = lastReleaseAt,
            HasReleaseNotes = hasReleaseNotes,
            HasSemVerReleaseTags = releases.Count > 0 ? semVerReleaseCount == releases.Count : null,
            MeanReleaseIntervalDays = ComputeAverageIntervalDays(publishedDates),
            MajorReleaseRatio = ComputeMajorReleaseRatio(parsedReleaseVersions),
            PrereleaseRatio = releases.Count > 0 ? prereleaseCount / (double)releases.Count : null,
            RapidReleaseCorrectionCount = CountRapidCorrections(publishedDates),
            HasVerifiedReleaseSignature = releases.Select(release => release.IsImmutable).FirstOrDefault()
        };
    }

    /// <summary>
    /// Counts the releases whose tag is a SemVer version, and returns the parsed versions of those that have a date.
    /// </summary>
    private static (int SemVerReleaseCount, List<(DateTimeOffset PublishedAt, NuGetVersion Version)> Versions)
        ParseReleaseVersions(IReadOnlyList<GitHubReleaseSample> releases)
    {
        int semVerReleaseCount = 0;
        List<(DateTimeOffset PublishedAt, NuGetVersion Version)> parsedReleaseVersions = [];

        foreach (GitHubReleaseSample release in releases)
        {
            if (!TryParseReleaseVersion(release.TagName, out NuGetVersion? parsedVersion) || parsedVersion is null)
            {
                continue;
            }

            semVerReleaseCount++;
            if (release.PublishedAt is { } publishedAt)
            {
                parsedReleaseVersions.Add((publishedAt, parsedVersion));
            }
        }

        return (semVerReleaseCount, parsedReleaseVersions);
    }

    /// <summary>Counts the releases that followed the previous one within three days.</summary>
    private static int CountRapidCorrections(List<DateTimeOffset> publishedDates)
    {
        int rapidCorrections = 0;
        for (int i = 1; i < publishedDates.Count; i++)
        {
            if ((publishedDates[i] - publishedDates[i - 1]).TotalDays <= 3)
            {
                rapidCorrections++;
            }
        }

        return rapidCorrections;
    }

    /// <summary>Strips v/release prefixes and tries to parse the tag as a NuGetVersion.</summary>
    private static bool TryParseReleaseVersion(string? tagName, out NuGetVersion? version)
    {
        version = null;
        if (string.IsNullOrWhiteSpace(tagName))
        {
            return false;
        }

        string normalized = tagName.Trim();
        if (normalized.StartsWith("release-", StringComparison.OrdinalIgnoreCase))
        {
            normalized = normalized["release-".Length..];
        }

        if (normalized.StartsWith("v", StringComparison.OrdinalIgnoreCase))
        {
            normalized = normalized[1..];
        }

        return NuGetVersion.TryParse(normalized, out version);
    }

    /// <summary>Computes the mean interval in days between consecutive dates.</summary>
    private static double? ComputeAverageIntervalDays(IReadOnlyList<DateTimeOffset> dates)
    {
        if (dates.Count < 2)
        {
            return null;
        }

        double total = 0;
        for (int i = 1; i < dates.Count; i++)
        {
            total += (dates[i] - dates[i - 1]).TotalDays;
        }

        return total / (dates.Count - 1);
    }
}
