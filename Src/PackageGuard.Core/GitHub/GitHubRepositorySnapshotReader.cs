using System.Text.Json;
using PackageGuard.Core.Risk.Enrichment.GitHub;
using static PackageGuard.Core.Common.JsonElementReader;

namespace PackageGuard.Core.GitHub;

/// <summary>
/// Turns the responses of the <see cref="GitHubGraphQlQuery.RepositoryOverview"/> and
/// <see cref="GitHubGraphQlQuery.RepositoryFiles"/> queries into a <see cref="GitHubRepositorySnapshot"/>.
/// </summary>
internal static class GitHubRepositorySnapshotReader
{
    /// <summary>
    /// Reads the overview from the <c>data</c> element of a GraphQL response, or returns <see langword="null"/> when
    /// the response holds no repository or no root directory, as happens for an empty repository.
    /// </summary>
    /// <param name="data">The <c>data</c> element of the GraphQL response.</param>
    public static GitHubRepositorySnapshot? FindOverview(JsonElement data)
    {
        if (!TryGetObject(data, "repository", out JsonElement repository) ||
            !TryGetObject(repository, "root", out JsonElement root))
        {
            return null;
        }

        return new GitHubRepositorySnapshot
        {
            RootEntryNames = ReadEntries(root).Select(entry => entry.Name).ToArray(),
            WorkflowFilePaths = FindWorkflowFilePaths(repository),
            OwnerCreatedAt = TryGetObject(repository, "owner", out JsonElement owner)
                ? TryReadDate(owner, "createdAt")
                : null,
            Commits = ReadNodes(FindDefaultBranchCommit(repository), "history").Select(ReadCommit).ToArray(),
            Releases = ReadNodes(repository, "releases").Select(ReadRelease).ToArray()
        };
    }

    /// <summary>
    /// Adds the file texts and commit dates from the response of a <see cref="GitHubGraphQlQuery.RepositoryFiles"/>
    /// query to <paramref name="overview"/>, or returns <see langword="null"/> when the response holds no repository.
    /// </summary>
    /// <param name="overview">The snapshot read from the overview query.</param>
    /// <param name="data">The <c>data</c> element of the GraphQL response.</param>
    /// <param name="filePaths">The paths passed as <c>$f0</c>, <c>$f1</c> and so on, in that order.</param>
    /// <param name="historyPaths">The paths passed as <c>$h0</c>, <c>$h1</c> and so on, in that order.</param>
    public static GitHubRepositorySnapshot? FindWithFiles(GitHubRepositorySnapshot overview, JsonElement data,
        IReadOnlyList<string> filePaths, IReadOnlyList<string> historyPaths)
    {
        if (!TryGetObject(data, "repository", out JsonElement repository))
        {
            return null;
        }

        return overview with
        {
            FileTexts = ReadFileTexts(repository, filePaths),
            LatestCommitDates = ReadLatestCommitDates(FindDefaultBranchCommit(repository), historyPaths)
        };
    }

    /// <summary>
    /// Returns the paths of the files in <c>.github/workflows</c>, or <see langword="null"/> when there is no such
    /// directory.
    /// </summary>
    private static string[]? FindWorkflowFilePaths(JsonElement repository)
    {
        if (!TryGetObject(repository, "workflows", out JsonElement workflows))
        {
            return null;
        }

        return ReadEntries(workflows)
            .Where(entry => entry.Type == "blob")
            .Select(entry => $".github/workflows/{entry.Name}")
            .ToArray();
    }

    /// <summary>
    /// Enumerates the name and type of each entry of a GraphQL <c>Tree</c>.
    /// </summary>
    private static IEnumerable<(string Name, string? Type)> ReadEntries(JsonElement tree)
    {
        if (!tree.TryGetProperty("entries", out JsonElement entries) || entries.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        return entries.EnumerateArray()
            .Select(entry => (Name: TryReadString(entry, "name"), Type: TryReadString(entry, "type")))
            .Where(entry => !string.IsNullOrWhiteSpace(entry.Name))
            .Select(entry => (entry.Name!, entry.Type));
    }

    /// <summary>
    /// Returns the commit the default branch points at, or an undefined element when the repository has none.
    /// </summary>
    private static JsonElement FindDefaultBranchCommit(JsonElement repository) =>
        TryGetObject(repository, "defaultBranchRef", out JsonElement branch) &&
        TryGetObject(branch, "target", out JsonElement commit)
            ? commit
            : default;

    /// <summary>
    /// Reads a commit from the default branch history. GitHub leaves <c>signature</c> empty for an unsigned commit,
    /// which the REST API reports as not verified.
    /// </summary>
    private static GitHubCommitSample ReadCommit(JsonElement commit)
    {
        string? identity = null;
        if (TryGetObject(commit, "author", out JsonElement author))
        {
            identity = TryGetObject(author, "user", out JsonElement user)
                ? TryReadString(user, "login")
                : TryReadString(author, "email");
        }

        bool isVerified = TryGetObject(commit, "signature", out JsonElement signature) &&
                          signature.TryGetProperty("isValid", out JsonElement isValid) &&
                          isValid.ValueKind == JsonValueKind.True;

        return new GitHubCommitSample(identity, TryReadDate(commit, "authoredDate"), isVerified);
    }

    /// <summary>
    /// Reads a release, using its creation date when it was never published.
    /// </summary>
    private static GitHubReleaseSample ReadRelease(JsonElement release) => new(
        TryReadString(release, "tagName"),
        TryReadString(release, "description"),
        TryReadDate(release, "publishedAt") ?? TryReadDate(release, "createdAt"),
        release.TryGetProperty("isPrerelease", out JsonElement prerelease) && prerelease.ValueKind == JsonValueKind.True,
        release.TryGetProperty("immutable", out JsonElement immutable) &&
        immutable.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? immutable.GetBoolean()
            : null);

    /// <summary>
    /// Reads the text of each requested file. A file that does not exist is recorded as empty, but a file whose text
    /// GitHub withheld, because it is binary or too large, is left out so that it is read through REST instead.
    /// </summary>
    private static Dictionary<string, string> ReadFileTexts(JsonElement repository, IReadOnlyList<string> filePaths)
    {
        Dictionary<string, string> texts = new(StringComparer.Ordinal);
        for (int index = 0; index < filePaths.Count; index++)
        {
            if (!TryGetObject(repository, $"f{index}", out JsonElement blob))
            {
                texts[filePaths[index]] = string.Empty;
            }
            else if (TryReadString(blob, "text") is { } text)
            {
                texts[filePaths[index]] = text;
            }
        }

        return texts;
    }

    /// <summary>
    /// Reads the date of the most recent commit to each requested path, which is <see langword="null"/> for a path
    /// that no commit touched.
    /// </summary>
    private static Dictionary<string, DateTimeOffset?> ReadLatestCommitDates(JsonElement commit,
        IReadOnlyList<string> historyPaths)
    {
        Dictionary<string, DateTimeOffset?> dates = new(StringComparer.Ordinal);
        if (commit.ValueKind != JsonValueKind.Object)
        {
            return dates;
        }

        for (int index = 0; index < historyPaths.Count; index++)
        {
            JsonElement latest = ReadNodes(commit, $"h{index}").FirstOrDefault();
            dates[historyPaths[index]] = latest.ValueKind == JsonValueKind.Object
                ? TryReadDate(latest, "committedDate")
                : null;
        }

        return dates;
    }

    /// <summary>
    /// Enumerates the <c>nodes</c> of a GraphQL connection, skipping the nulls GraphQL can return for them.
    /// </summary>
    private static IEnumerable<JsonElement> ReadNodes(JsonElement owner, string connectionName)
    {
        if (!TryGetObject(owner, connectionName, out JsonElement connection) ||
            !connection.TryGetProperty("nodes", out JsonElement nodes) ||
            nodes.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        return nodes.EnumerateArray().Where(node => node.ValueKind == JsonValueKind.Object);
    }

    /// <summary>
    /// Returns <see langword="true"/> when <paramref name="owner"/> is an object with a non-null object property
    /// named <paramref name="propertyName"/>.
    /// </summary>
    private static bool TryGetObject(JsonElement owner, string propertyName, out JsonElement value)
    {
        value = default;
        return owner.ValueKind == JsonValueKind.Object &&
               owner.TryGetProperty(propertyName, out value) &&
               value.ValueKind == JsonValueKind.Object;
    }
}
