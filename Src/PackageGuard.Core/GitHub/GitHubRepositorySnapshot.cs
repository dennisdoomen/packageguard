using PackageGuard.Core.Risk.Enrichment.GitHub;

namespace PackageGuard.Core.GitHub;

/// <summary>
/// The repository data that GraphQL returned up front, so that the signal collectors can read it without sending a
/// REST request each.
/// </summary>
/// <remarks>
/// The snapshot only answers for what it holds. A file or path it was not asked for is unknown rather than missing,
/// and the collectors read it through REST instead.
/// </remarks>
internal sealed record GitHubRepositorySnapshot
{
    /// <summary>
    /// The names of the files and directories in the repository root.
    /// </summary>
    public required IReadOnlyList<string> RootEntryNames { get; init; }

    /// <summary>
    /// The paths of the files in <c>.github/workflows</c>, or <see langword="null"/> when that directory does not exist.
    /// </summary>
    public required IReadOnlyList<string>? WorkflowFilePaths { get; init; }

    /// <summary>
    /// The date the user or organization that owns the repository created its account.
    /// </summary>
    public required DateTimeOffset? OwnerCreatedAt { get; init; }

    /// <summary>
    /// The most recent commits on the default branch, newest first.
    /// </summary>
    public required IReadOnlyList<GitHubCommitSample> Commits { get; init; }

    /// <summary>
    /// The most recent releases, newest first.
    /// </summary>
    public required IReadOnlyList<GitHubReleaseSample> Releases { get; init; }

    /// <summary>
    /// The text of each file the snapshot read, keyed by its path. A file that does not exist maps to an empty string.
    /// </summary>
    public IReadOnlyDictionary<string, string> FileTexts { get; init; } = new Dictionary<string, string>();

    /// <summary>
    /// The date of the most recent commit to each path the snapshot asked about, keyed by that path.
    /// </summary>
    public IReadOnlyDictionary<string, DateTimeOffset?> LatestCommitDates { get; init; } =
        new Dictionary<string, DateTimeOffset?>();

    /// <summary>
    /// Returns <see langword="true"/> when the snapshot holds the text of <paramref name="path"/>, which is empty when
    /// the file does not exist, and <see langword="false"/> when the snapshot did not read that path.
    /// </summary>
    public bool TryGetText(string path, out string text)
    {
        text = FileTexts.GetValueOrDefault(path, string.Empty);
        return FileTexts.ContainsKey(path);
    }

    /// <summary>
    /// Returns <see langword="true"/> when the snapshot asked for the most recent commit to <paramref name="path"/>,
    /// and <see langword="false"/> when it did not.
    /// </summary>
    public bool TryGetLatestCommitDate(string path, out DateTimeOffset? date)
    {
        date = LatestCommitDates.GetValueOrDefault(path);
        return LatestCommitDates.ContainsKey(path);
    }
}
