using System.Text.Json;
using PackageGuard.Core.GitHub;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;
using static PackageGuard.Core.Common.JsonElementReader;

namespace PackageGuard.Core.Risk.Enrichment.GitHub;

/// <summary>
/// Collects what a repository's workflow files reveal about testing, coverage, reproducible builds, provenance and
/// dependency update automation.
/// </summary>
internal sealed class GitHubWorkflowFileCollector
{
    /// <summary>
    /// The number of workflow files that are downloaded through REST, where every file costs a request. The signals
    /// read from them are keyword matches that saturate after a handful of files.
    /// </summary>
    private const int WorkflowFileSampleSize = 5;

    /// <summary>
    /// The number of workflow files read from the repository snapshot, which fetches them all in the same GraphQL
    /// query.
    /// </summary>
    public const int SnapshotWorkflowFileSampleSize = 50;

    /// <summary>
    /// Limits the reusable workflows read per repository on top of its own workflows, including workflows reached
    /// through nested calls.
    /// </summary>
    private const int ReusableWorkflowLimit = 20;

    private readonly GitHubApiClient apiClient;
    private readonly GitHubRepositoryFiles files;
    private readonly GitHubDependabotCollector dependabot;

    /// <summary>Creates a collector that sends its requests through the given client.</summary>
    /// <param name="apiClient">The client to send GitHub API requests through.</param>
    public GitHubWorkflowFileCollector(GitHubApiClient apiClient)
    {
        this.apiClient = apiClient;
        files = new GitHubRepositoryFiles(apiClient);
        dependabot = new GitHubDependabotCollector(apiClient);
    }

    /// <summary>
    /// Reads the workflow YAML files and detects signals for testing, coverage, reproducibility, and dependency
    /// automation. A repository without a <c>.github</c> directory has no workflows, so nothing is requested.
    /// </summary>
    public Task<Tracked<GitHubWorkflowFileSignals>> CollectAsync(GitHubRepositoryContext repository, string[] rootFiles)
    {
        return rootFiles.Contains(".github", StringComparer.OrdinalIgnoreCase)
            ? GitHubRequestTracker.TrackAsync(() => ReadWorkflowFiles(repository, rootFiles))
            : Task.FromResult(new Tracked<GitHubWorkflowFileSignals>(DetectSignals(string.Empty, string.Empty, rootFiles), true));
    }

    /// <summary>
    /// Selects the workflow files that are read out of the given paths in <c>.github/workflows</c>.
    /// </summary>
    /// <param name="workflowPaths">The paths of the files in <c>.github/workflows</c>.</param>
    /// <param name="sampleSize">The most workflow files to read.</param>
    public static IEnumerable<string> SelectWorkflowSample(IEnumerable<string> workflowPaths, int sampleSize) =>
        workflowPaths.Where(IsYamlFile).Take(sampleSize);

    /// <summary>Downloads a sample of the workflow files and searches them for the signals.</summary>
    private async Task<GitHubWorkflowFileSignals> ReadWorkflowFiles(GitHubRepositoryContext repository,
        string[] rootFiles)
    {
        try
        {
            string[]? paths = await FindWorkflowPathsAsync(repository);
            if (paths is null)
            {
                return DetectSignals(string.Empty, string.Empty, rootFiles);
            }

            // A workflow outside the sample can only add a signal, which lowers the risk, so leaving it unread keeps the
            // score on the safe side and does not make the profile incomplete.
            int sampleSize = repository.Snapshot is null ? WorkflowFileSampleSize : SnapshotWorkflowFileSampleSize;
            string[] sample = SelectWorkflowSample(paths, sampleSize).ToArray();
            var reading = new WorkflowReading(sample.Length + ReusableWorkflowLimit);
            foreach (string path in sample)
            {
                await ReadWorkflow(repository, path, reading);
            }

            string combined = string.Join("\n", reading.Contents).ToLowerInvariant();
            string dependabotConfig = await dependabot.GetConfigAsync(repository, combined);

            return DetectSignals(combined, dependabotConfig, rootFiles);
        }
        catch
        {
            GitHubRequestFailureScope.ReportFailure();
            return new GitHubWorkflowFileSignals();
        }
    }

    /// <summary>
    /// Returns the paths of the YAML files in <c>.github/workflows</c>, taken from the repository snapshot when there
    /// is one, or <see langword="null"/> when the directory does not exist or its listing could not be read.
    /// </summary>
    private async Task<string[]?> FindWorkflowPathsAsync(GitHubRepositoryContext repository)
    {
        if (repository.Snapshot is not null)
        {
            return repository.Snapshot.WorkflowFilePaths?.Where(IsYamlFile).ToArray();
        }

        using JsonDocument? workflowsDoc = await apiClient.GetJsonAsync(
            $"{repository.ApiRoot}/contents/.github/workflows?ref={repository.EscapedDefaultBranch}",
            fields: GitHubResponseFields.Of("path"));

        if (workflowsDoc is not null && workflowsDoc.RootElement.ValueKind != JsonValueKind.Array)
        {
            GitHubRequestFailureScope.ReportFailure();
            return null;
        }

        return workflowsDoc?.RootElement.EnumerateArray()
            .Select(item => TryReadString(item, "path"))
            .OfType<string>()
            .Where(IsYamlFile)
            .ToArray();
    }

    private static bool IsYamlFile(string path) =>
        path.EndsWith(".yml", StringComparison.OrdinalIgnoreCase) ||
        path.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase);

    private async Task ReadWorkflow(GitHubRepositoryContext repository, string path, WorkflowReading reading)
    {
        string key = $"{repository.ApiRoot}/{path}@{repository.DefaultBranch}";
        if (!reading.Visited.Add(key))
        {
            return;
        }

        if (reading.Visited.Count > reading.Limit)
        {
            GitHubRequestFailureScope.ReportFailure();
            return;
        }

        string content = await files.TryGetContentAsync(repository, path);
        if (string.IsNullOrWhiteSpace(content))
        {
            GitHubRequestFailureScope.ReportFailure();
            return;
        }

        reading.Contents.Add(content);
        foreach (string reference in ReadReusableWorkflowReferences(content))
        {
            (GitHubRepositoryContext? target, string? targetPath) = ResolveReference(repository, reference);
            if (target is null || targetPath is null)
            {
                GitHubRequestFailureScope.ReportFailure();
            }
            else
            {
                await ReadWorkflow(target, targetPath, reading);
            }
        }
    }

    /// <summary>
    /// Returns the reusable workflows that the jobs of the given workflow call.
    /// </summary>
    /// <remarks>
    /// A workflow that is not valid YAML, or whose jobs are not shaped the way GitHub expects, is rejected by GitHub
    /// too, so it never runs and calls no reusable workflow. Its text still counts towards the keyword signals, so such
    /// a file does not make the signals of the repository incomplete.
    /// </remarks>
    private static IEnumerable<string> ReadReusableWorkflowReferences(string content)
    {
        var yaml = new YamlStream();
        try
        {
            yaml.Load(new StringReader(content));
        }
        catch (YamlException)
        {
            return [];
        }

        if (yaml.Documents.FirstOrDefault()?.RootNode is not YamlMappingNode root ||
            !root.Children.TryGetValue(new YamlScalarNode("jobs"), out YamlNode? jobsNode) ||
            jobsNode is not YamlMappingNode jobs)
        {
            return [];
        }

        return jobs.Children.Values.OfType<YamlMappingNode>()
            .Select(job => job.Children.TryGetValue(new YamlScalarNode("uses"), out YamlNode? uses) ? uses : null)
            .OfType<YamlScalarNode>()
            .Select(uses => uses.Value ?? string.Empty)
            .ToArray();
    }

    private static (GitHubRepositoryContext? Repository, string? Path) ResolveReference(
        GitHubRepositoryContext repository, string reference)
    {
        string? localPath = FindLocalWorkflowPath(reference);
        if (localPath is not null)
        {
            return (repository, localPath);
        }

        int at = reference.LastIndexOf('@');
        string[] parts = at > 0 ? reference[..at].Split('/') : [];
        if (parts.Length != 5 || parts[2] != ".github" || parts[3] != "workflows" ||
            string.IsNullOrWhiteSpace(parts[0]) || string.IsNullOrWhiteSpace(parts[1]) ||
            !IsWorkflowFileName(parts[4]) || at == reference.Length - 1)
        {
            return (null, null);
        }

        string owner = parts[0];
        string name = parts[1];
        string apiRoot = $"https://api.github.com/repos/{Uri.EscapeDataString(owner)}/{Uri.EscapeDataString(name)}";
        return (new GitHubRepositoryContext(apiRoot, reference[(at + 1)..], owner, name, false, string.Empty, null),
            $".github/workflows/{parts[4]}");
    }

    /// <summary>
    /// Returns the path of a workflow in the same repository, or <see langword="null"/> if the reference points elsewhere.
    /// </summary>
    /// <remarks>
    /// A repository that uses the GitHub Actions lockfile starts such a reference with <c>$/</c> instead of <c>./</c>.
    /// </remarks>
    private static string? FindLocalWorkflowPath(string reference)
    {
        bool isLocal = reference.StartsWith("./", StringComparison.Ordinal) ||
                       reference.StartsWith("$/", StringComparison.Ordinal);

        string path = isLocal ? reference[2..] : string.Empty;
        return path.StartsWith(".github/workflows/", StringComparison.Ordinal) &&
               IsWorkflowFileName(path[".github/workflows/".Length..])
            ? path
            : null;
    }

    private static bool IsWorkflowFileName(string name) =>
        !string.IsNullOrWhiteSpace(name) && name is not "." and not ".." && !name.Contains('/') &&
        !name.Contains('\\') && (name.EndsWith(".yml", StringComparison.OrdinalIgnoreCase) ||
                                name.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase));

    /// <summary>Searches the combined workflow content and the root listing for the workflow signals.</summary>
    private static GitHubWorkflowFileSignals DetectSignals(string combined, string dependabotConfig, string[] rootFiles)
    {
        return new GitHubWorkflowFileSignals
        {
            HasProvenanceAttestation = ContainsAny(combined, "slsa", "provenance", "attest"),
            HasCoverageSignal = ContainsAny(combined, "coverage", "codecov", "coveralls", "coverlet"),
            HasReproducibleBuildSignal = ContainsAny(combined, "deterministic", "reproducible", "source-build"),
            HasDependencyUpdateAutomation = !string.IsNullOrWhiteSpace(dependabotConfig) ||
                                            ContainsAny(combined, "dependabot", "renovate") ||
                                            HasAnyRootFile(rootFiles, "renovate.json", "renovate.json5"),
            HasTestSignal = ContainsAny(combined, "dotnet test", "npm test", "pnpm test", "yarn test", "pytest", "junit") ||
                            HasAnyRootFile(rootFiles, "test", "tests", "spec", "specs"),
            PlatformCount = CountPlatforms(combined)
        };
    }

    /// <summary>Counts the distinct operating system platforms the workflows run on.</summary>
    private static int CountPlatforms(string combined) =>
        new[] { "ubuntu", "windows", "macos", "self-hosted" }
            .Count(platform => combined.Contains(platform, StringComparison.OrdinalIgnoreCase));

    /// <summary>Returns true if the content contains any of the keywords, ignoring case.</summary>
    private static bool ContainsAny(string content, params string[] keywords) =>
        keywords.Any(keyword => content.Contains(keyword, StringComparison.OrdinalIgnoreCase));

    /// <summary>Returns true if the repository root contains any of the given files or directories, ignoring case.</summary>
    private static bool HasAnyRootFile(string[] rootFiles, params string[] names) =>
        names.Any(name => rootFiles.Contains(name, StringComparer.OrdinalIgnoreCase));

    /// <summary>
    /// Tracks the workflows read for one repository, so that a workflow reached twice is read once and nested calls
    /// stop at <paramref name="Limit"/> workflows.
    /// </summary>
    /// <param name="Limit">The most workflows to read, the repository's own and the reusable ones together.</param>
    private sealed record WorkflowReading(int Limit)
    {
        /// <summary>
        /// The keys of the workflows read so far.
        /// </summary>
        public HashSet<string> Visited { get; } = new(StringComparer.Ordinal);

        /// <summary>
        /// The text of the workflows read so far.
        /// </summary>
        public List<string> Contents { get; } = [];
    }
}
