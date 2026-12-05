using System.Text.Json;
using PackageGuard.Core.GitHub;

namespace PackageGuard.Core.Risk.Enrichment.GitHub;

/// <summary>
/// Collects, in two GraphQL requests, the repository listing, commits, releases and the files the signal collectors
/// read, which over REST cost one request each.
/// </summary>
internal sealed class GitHubSnapshotCollector
{
    /// <summary>
    /// The number of commits on the default branch that the maintainer activity is computed from, matching the single
    /// page that the REST API returns.
    /// </summary>
    private const int CommitSampleSize = 100;

    private readonly GitHubApiClient apiClient;

    /// <summary>
    /// Creates a collector that sends its requests through the given client.
    /// </summary>
    /// <param name="apiClient">The client to send GitHub API requests through.</param>
    public GitHubSnapshotCollector(GitHubApiClient apiClient)
    {
        this.apiClient = apiClient;
    }

    /// <summary>
    /// Returns the snapshot of the repository, or <see langword="null"/> when GraphQL is unavailable because no token
    /// is configured, or when either query did not come back with a repository. The collectors then use REST.
    /// </summary>
    /// <param name="ownerLogin">The login of the user or organization that owns the repository.</param>
    /// <param name="repositoryName">The name of the repository, without its owner.</param>
    public async Task<GitHubRepositorySnapshot?> FindAsync(string ownerLogin, string repositoryName)
    {
        if (!apiClient.SupportsGraphQl)
        {
            return null;
        }

        GitHubRepositorySnapshot? overview = await FindOverviewAsync(ownerLogin, repositoryName);
        return overview is null ? null : await FindWithFilesAsync(overview, ownerLogin, repositoryName);
    }

    private async Task<GitHubRepositorySnapshot?> FindOverviewAsync(string ownerLogin, string repositoryName)
    {
        Dictionary<string, object> variables = new()
        {
            ["owner"] = ownerLogin,
            ["name"] = repositoryName,
            ["commitSampleSize"] = CommitSampleSize,
            ["releaseSampleSize"] = GitHubReleaseCollector.ReleaseSampleSize
        };

        using JsonDocument? data = await apiClient.PostGraphQlAsync(GitHubGraphQlQuery.RepositoryOverview, variables);
        return data is null ? null : GitHubRepositorySnapshotReader.FindOverview(data.RootElement);
    }

    /// <summary>
    /// Reads the files that the root and workflow listings show the collectors will need, and the date of the last
    /// commit to the README and the changelog.
    /// </summary>
    private async Task<GitHubRepositorySnapshot?> FindWithFilesAsync(GitHubRepositorySnapshot overview,
        string ownerLogin, string repositoryName)
    {
        string[] rootFiles = overview.RootEntryNames.ToArray();
        string[] filePaths = SelectFilePaths(overview, rootFiles);
        string[] historyPaths = SelectHistoryPaths(rootFiles);

        if (filePaths.Length == 0 && historyPaths.Length == 0)
        {
            return overview;
        }

        Dictionary<string, object> variables = new() { ["owner"] = ownerLogin, ["name"] = repositoryName };
        AddPathVariables(variables, "f", filePaths.Select(path => $"HEAD:{path}"));
        AddPathVariables(variables, "h", historyPaths);

        string query = GitHubGraphQlQuery.RepositoryFiles(filePaths.Length, historyPaths.Length);
        using JsonDocument? data = await apiClient.PostGraphQlAsync(query, variables);
        return data is null
            ? null
            : GitHubRepositorySnapshotReader.FindWithFiles(overview, data.RootElement, filePaths, historyPaths);
    }

    /// <summary>
    /// Selects the files that the README, changelog, security policy and workflow collectors read.
    /// </summary>
    private static string[] SelectFilePaths(GitHubRepositorySnapshot overview, string[] rootFiles)
    {
        bool hasGitHubDirectory = rootFiles.Contains(".github", StringComparer.OrdinalIgnoreCase);

        IEnumerable<string?> paths =
        [
            GitHubReadmeCollector.FindReadmeFileName(rootFiles),
            GitHubChangelogCollector.FindChangelogFileName(rootFiles),
            GitHubSecurityPolicyCollector.FindSecurityPolicyPath(rootFiles),
            hasGitHubDirectory ? GitHubDependabotCollector.ConfigurationPath : null,
            ..GitHubWorkflowFileCollector.SelectWorkflowSample(overview.WorkflowFilePaths ?? [],
                GitHubWorkflowFileCollector.SnapshotWorkflowFileSampleSize)
        ];

        return paths.OfType<string>().Distinct(StringComparer.Ordinal).ToArray();
    }

    /// <summary>
    /// Selects the files whose last change date the README and changelog collectors report.
    /// </summary>
    private static string[] SelectHistoryPaths(string[] rootFiles)
    {
        IEnumerable<string?> paths =
        [
            GitHubReadmeCollector.FindReadmeFileName(rootFiles),
            GitHubChangelogCollector.FindChangelogFileName(rootFiles)
        ];

        return paths.OfType<string>().ToArray();
    }

    private static void AddPathVariables(Dictionary<string, object> variables, string prefix, IEnumerable<string> values)
    {
        foreach ((string value, int index) in values.Select((value, index) => (value, index)))
        {
            variables[$"{prefix}{index}"] = value;
        }
    }
}
