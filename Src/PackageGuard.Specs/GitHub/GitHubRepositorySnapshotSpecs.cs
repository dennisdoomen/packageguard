using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PackageGuard.Core.GitHub;
using PackageGuard.Core.Package;
using PackageGuard.Core.Risk.Enrichment;
using PackageGuard.Specs.Common;

namespace PackageGuard.Specs.GitHub;

[TestClass]
[DoNotParallelize]
public class GitHubRepositorySnapshotSpecs
{
    [TestInitialize]
    public void ClearSharedState() => GitHubRepositoryRiskEnricher.ClearCache();

    [TestCleanup]
    public void ClearSharedStateAfterwards() => GitHubRepositoryRiskEnricher.ClearCache();

    [TestMethod]
    public async Task Reads_the_files_commits_releases_and_owner_through_graphql_when_a_token_is_configured()
    {
        // Arrange
        var repository = new FakeGitHubRepository();
        var handler = new ScriptedHttpMessageHandler((request, _) => repository.Respond(request));
        using var client = new GitHubApiClient(NullLogger.Instance, "secret-token", responseCache: null, handler);
        var enricher = new GitHubRepositoryRiskEnricher(NullLogger.Instance, client);

        // Act
        await enricher.EnrichAsync(CreatePackage());

        // Assert
        handler.RequestedUrls.Where(url => !url.EndsWith("/graphql", StringComparison.Ordinal)).Should().BeEquivalentTo(
            "https://api.github.com/repos/acme/widget",
            "https://api.github.com/repos/acme/widget/contributors?per_page=100",
            "https://api.github.com/repos/acme/widget/actions/runs?branch=main&per_page=10",
            "https://api.github.com/repos/acme/widget/branches/main");
    }

    [TestMethod]
    public async Task Collects_the_same_signals_through_graphql_as_through_rest()
    {
        // Arrange
        var repository = new FakeGitHubRepository();
        var handler = new ScriptedHttpMessageHandler((request, _) => repository.Respond(request));
        using var restClient = new GitHubApiClient(NullLogger.Instance, apiKey: null, responseCache: null, handler);
        using var graphQlClient = new GitHubApiClient(NullLogger.Instance, "secret-token", responseCache: null, handler);
        PackageInfo collectedThroughRest = CreatePackage();
        PackageInfo collectedThroughGraphQl = CreatePackage();

        // Act
        await new GitHubRepositoryRiskEnricher(NullLogger.Instance, restClient).EnrichAsync(collectedThroughRest);
        GitHubRepositoryRiskEnricher.ClearCache();
        await new GitHubRepositoryRiskEnricher(NullLogger.Instance, graphQlClient).EnrichAsync(collectedThroughGraphQl);

        // Assert
        collectedThroughRest.HasGitHubRiskData.Should().BeTrue();
        collectedThroughGraphQl.Should().BeEquivalentTo(collectedThroughRest, options => options
            .Excluding(package => package.MedianMaintainerActivityDays));

        // The activity is measured against the clock, which moved on between the two runs.
        collectedThroughGraphQl.MedianMaintainerActivityDays.Should()
            .BeApproximately(collectedThroughRest.MedianMaintainerActivityDays!.Value, 0.01);
    }

    [TestMethod]
    public async Task Reads_the_files_through_rest_when_the_graphql_query_fails()
    {
        // Arrange
        var repository = new FakeGitHubRepository { IsGraphQlFailing = true };
        var handler = new ScriptedHttpMessageHandler((request, _) => repository.Respond(request));
        using var client = new GitHubApiClient(NullLogger.Instance, "secret-token", responseCache: null, handler);
        var enricher = new GitHubRepositoryRiskEnricher(NullLogger.Instance, client);
        PackageInfo package = CreatePackage();

        // Act
        await enricher.EnrichAsync(package);

        // Assert
        handler.RequestedUrls.Should().Contain(url => url.Contains("/contents/CHANGELOG.md"));
        package.HasChangelog.Should().BeTrue();
    }

    [TestMethod]
    public async Task Reads_an_empty_repository_through_rest()
    {
        // Arrange
        var repository = new FakeGitHubRepository { IsEmpty = true };
        var handler = new ScriptedHttpMessageHandler((request, _) => repository.Respond(request));
        using var client = new GitHubApiClient(NullLogger.Instance, "secret-token", responseCache: null, handler);
        var enricher = new GitHubRepositoryRiskEnricher(NullLogger.Instance, client);

        // Act
        await enricher.EnrichAsync(CreatePackage());

        // Assert
        handler.RequestedUrls.Should().Contain(url => url.Contains("/contents?ref="),
            "the snapshot holds no root listing for a repository without commits");
    }

    [TestMethod]
    public async Task Does_not_look_for_workflows_in_a_repository_without_a_workflows_directory()
    {
        // Arrange
        var repository = new FakeGitHubRepository();
        repository.Files.Remove(".github/workflows/ci.yml");

        var handler = new ScriptedHttpMessageHandler((request, _) => repository.Respond(request));
        using var client = new GitHubApiClient(NullLogger.Instance, "secret-token", responseCache: null, handler);
        var enricher = new GitHubRepositoryRiskEnricher(NullLogger.Instance, client);
        PackageInfo package = CreatePackage();

        // Act
        await enricher.EnrichAsync(package);

        // Assert
        handler.RequestedUrls.Should().NotContain(url => url.Contains("/contents"));
        package.HasCoverageWorkflowSignal.Should().BeFalse();
    }

    [TestMethod]
    public async Task Reads_every_workflow_of_a_repository_with_many_workflows_through_graphql()
    {
        // Arrange
        var repository = new FakeGitHubRepository();
        repository.Files.Remove(".github/workflows/ci.yml");
        foreach (int index in Enumerable.Range(1, 6))
        {
            repository.Files[$".github/workflows/{index}.yml"] =
                """
                jobs:
                  build:
                    runs-on: ubuntu-latest
                """;
        }

        repository.Files[".github/workflows/7.yml"] =
            """
            jobs:
              build:
                runs-on: ubuntu-latest
                steps:
                  - run: dotnet test --collect coverlet
            """;

        var handler = new ScriptedHttpMessageHandler((request, _) => repository.Respond(request));
        using var client = new GitHubApiClient(NullLogger.Instance, "secret-token", responseCache: null, handler);
        var enricher = new GitHubRepositoryRiskEnricher(NullLogger.Instance, client);
        PackageInfo package = CreatePackage();

        // Act
        await enricher.EnrichAsync(package);

        // Assert
        package.HasCoverageWorkflowSignal.Should().BeTrue("the seventh workflow collects coverage");
        package.HasIncompleteGitHubRiskData.Should().BeFalse("no workflow was left unread");
        handler.RequestedUrls.Should().NotContain(url => url.Contains("/contents"));
    }

    [TestMethod]
    public async Task Reads_a_reusable_workflow_from_another_repository_through_rest()
    {
        // Arrange
        var repository = new FakeGitHubRepository
        {
            Files =
            {
                [".github/workflows/ci.yml"] =
                    """
                    jobs:
                      build:
                        uses: acme/shared/.github/workflows/build.yml@main
                    """
            }
        };

        var handler = new ScriptedHttpMessageHandler((request, _) => repository.Respond(request));
        using var client = new GitHubApiClient(NullLogger.Instance, "secret-token", responseCache: null, handler);
        var enricher = new GitHubRepositoryRiskEnricher(NullLogger.Instance, client);

        // Act
        await enricher.EnrichAsync(CreatePackage());

        // Assert
        handler.RequestedUrls.Should().Contain(
            "https://api.github.com/repos/acme/shared/contents/.github%2Fworkflows%2Fbuild.yml?ref=main");
    }

    [TestMethod]
    public async Task Every_graphql_query_declares_uses_and_passes_the_same_variables()
    {
        // Arrange
        var repository = new FakeGitHubRepository();
        var handler = new ScriptedHttpMessageHandler((request, _) => repository.Respond(request));
        using var client = new GitHubApiClient(NullLogger.Instance, "secret-token", responseCache: null, handler);
        var enricher = new GitHubRepositoryRiskEnricher(NullLogger.Instance, client);

        // Act
        await enricher.EnrichAsync(CreatePackage());

        // Assert
        string[] graphQlBodies = handler.RequestBodies.Where(body => body.Contains("\"query\"")).ToArray();
        graphQlBodies.Should().HaveCount(3, "the overview, the files and the activity each take one query");

        foreach (string body in graphQlBodies)
        {
            using JsonDocument request = JsonDocument.Parse(body);
            string query = request.RootElement.GetProperty("query").GetString() ?? string.Empty;
            int bodyStart = query.IndexOf('{');

            string[] declared = Regex.Matches(query[..bodyStart], @"\$(\w+):").Select(match => match.Groups[1].Value).ToArray();
            string[] used = Regex.Matches(query[bodyStart..], @"\$(\w+)").Select(match => match.Groups[1].Value).Distinct().ToArray();
            string[] passed = request.RootElement.GetProperty("variables").EnumerateObject().Select(variable => variable.Name).ToArray();

            used.Should().BeEquivalentTo(declared, "GitHub rejects a query that declares a variable it does not use");
            passed.Should().BeEquivalentTo(declared);
        }
    }

    [TestMethod]
    public async Task Never_sends_a_graphql_request_without_a_token()
    {
        // Arrange
        var repository = new FakeGitHubRepository();
        var handler = new ScriptedHttpMessageHandler((request, _) => repository.Respond(request));
        using var client = new GitHubApiClient(NullLogger.Instance, apiKey: null, responseCache: null, handler);
        var enricher = new GitHubRepositoryRiskEnricher(NullLogger.Instance, client);

        // Act
        await enricher.EnrichAsync(CreatePackage());

        // Assert
        handler.RequestedUrls.Should().NotContain(url => url.EndsWith("/graphql", StringComparison.Ordinal));
    }

    private static PackageInfo CreatePackage() =>
        new()
        {
            Name = "Acme.Widget",
            Version = "1.0.0",
            Source = "NuGet",
            RepositoryUrl = "https://github.com/acme/widget"
        };
}

/// <summary>
/// A single fake repository that answers both the REST and the GraphQL API from the same files, commits and releases,
/// so that a spec can compare what the two routes collect.
/// </summary>
internal sealed class FakeGitHubRepository
{
    private static readonly string RecentDate = DateTimeOffset.UtcNow.AddDays(-10).ToString("O");
    private static readonly string OlderDate = DateTimeOffset.UtcNow.AddDays(-40).ToString("O");

    /// <summary>
    /// The files on the default branch, keyed by their path.
    /// </summary>
    public Dictionary<string, string> Files { get; } = new(StringComparer.Ordinal)
    {
        ["README.md"] = "# Widget\n" + string.Concat(Enumerable.Repeat("Widgets make everything better. ", 20)),
        ["CHANGELOG.md"] = "# Changelog\n" + string.Concat(Enumerable.Repeat("- Fixed a bug in the widget.\n", 10)),
        ["SECURITY.md"] = "Report a vulnerability through a private advisory, not in a public issue.",
        [".github/workflows/ci.yml"] =
            "jobs:\n  build:\n    runs-on: ubuntu-latest\n    steps:\n      - run: dotnet test --collect coverlet",
        [".github/dependabot.yml"] = "version: 2"
    };

    /// <summary>
    /// Makes every GraphQL request come back with errors, as when the token lacks access.
    /// </summary>
    public bool IsGraphQlFailing { get; init; }

    /// <summary>
    /// Makes the repository have no commits, so that it has no root directory either.
    /// </summary>
    public bool IsEmpty { get; init; }

    /// <summary>
    /// Returns the response GitHub would give for the request.
    /// </summary>
    public HttpResponseMessage Respond(HttpRequestMessage request)
    {
        if (request.RequestUri!.AbsolutePath == "/graphql")
        {
            return ScriptedResponse.Json(RespondToGraphQl(request.Content!.ReadAsStringAsync().Result));
        }

        string body = FindRestBody(request.RequestUri.ToString());
        return body is null ? ScriptedResponse.NotFound() : ScriptedResponse.Json(body);
    }

    private string[] RootEntryNames =>
        Files.Keys.Select(path => path.Split('/')[0]).Append("src").Distinct().ToArray();

    private string[] WorkflowPaths =>
        Files.Keys.Where(path => path.StartsWith(".github/workflows/", StringComparison.Ordinal)).ToArray();

    private string RespondToGraphQl(string requestBody)
    {
        using JsonDocument request = JsonDocument.Parse(requestBody);
        string query = request.RootElement.GetProperty("query").GetString() ?? string.Empty;
        JsonElement variables = request.RootElement.GetProperty("variables");

        if (IsGraphQlFailing)
        {
            return """{"errors":[{"message":"Resource not accessible by integration"}]}""";
        }

        return query switch
        {
            _ when query.StartsWith("query RepositoryOverview", StringComparison.Ordinal) => Overview(),
            _ when query.StartsWith("query RepositoryFiles", StringComparison.Ordinal) => FilesAndHistory(variables),
            _ => EmptyActivity
        };
    }

    private string Overview()
    {
        var repository = new Dictionary<string, object>
        {
            ["owner"] = new { createdAt = "2015-01-01T00:00:00Z" },
            ["root"] = IsEmpty ? null : new { entries = RootEntryNames.Select(name => new { name, type = Files.ContainsKey(name) ? "blob" : "tree" }) },
            ["workflows"] = WorkflowPaths.Length == 0
                ? null
                : new { entries = WorkflowPaths.Select(path => new { name = path.Split('/')[^1], type = "blob" }) },
            ["defaultBranchRef"] = new
            {
                target = new
                {
                    history = new
                    {
                        nodes = new[]
                        {
                            new
                            {
                                authoredDate = RecentDate,
                                author = new { email = "maintainer@acme.com", user = new { login = "maintainer" } },
                                signature = new { isValid = true }
                            }
                        }
                    }
                }
            },
            ["releases"] = new
            {
                nodes = new[]
                {
                    new
                    {
                        tagName = "v1.0.0", description = "First release", publishedAt = OlderDate,
                        createdAt = OlderDate, isPrerelease = false, immutable = true
                    }
                }
            }
        };

        return JsonSerializer.Serialize(new { data = new { repository } });
    }

    private string FilesAndHistory(JsonElement variables)
    {
        var repository = new Dictionary<string, object>();
        var history = new Dictionary<string, object>();

        foreach (JsonProperty variable in variables.EnumerateObject())
        {
            string value = variable.Value.GetString() ?? string.Empty;
            if (variable.Name.StartsWith('f'))
            {
                repository[variable.Name] = Files.TryGetValue(value["HEAD:".Length..], out string text) ? new { text } : null;
            }
            else if (variable.Name.StartsWith('h'))
            {
                history[variable.Name] = new { nodes = new[] { new { committedDate = RecentDate } } };
            }
        }

        repository["defaultBranchRef"] = new { target = history };
        return JsonSerializer.Serialize(new { data = new { repository } });
    }

    private const string EmptyActivity =
        """
        {"data":{"repository":{
          "openBugIssues":{"totalCount":0,"nodes":[]},
          "closedBugIssues":{"nodes":[]},
          "pullRequests":{"nodes":[]}}}}
        """;

    private string FindRestBody(string url) => url switch
    {
        "https://api.github.com/repos/acme/widget" =>
            """
            {"name":"widget","default_branch":"main","html_url":"https://github.com/acme/widget",
             "owner":{"login":"acme","type":"Organization"}}
            """,
        "https://api.github.com/orgs/acme" => """{"created_at":"2015-01-01T00:00:00Z"}""",
        _ when url.StartsWith("https://api.github.com/repos/acme/widget/contents?ref=", StringComparison.Ordinal) =>
            JsonSerializer.Serialize(RootEntryNames.Select(name => new { name })),
        _ when url.Contains("/contents/.github/workflows?ref=") =>
            WorkflowPaths.Length == 0 ? null : JsonSerializer.Serialize(WorkflowPaths.Select(path => new { path })),
        _ when url.Contains("/repos/acme/widget/contents/") => FileContent(url),
        _ when url.EndsWith("/readme", StringComparison.Ordinal) => FileContentOf("README.md"),
        _ when url.Contains("&path=") => JsonSerializer.Serialize(new[] { new { commit = new { author = new { date = RecentDate } } } }),
        _ when url.Contains("/commits?") => JsonSerializer.Serialize(new[]
        {
            new
            {
                author = new { login = "maintainer" },
                commit = new
                {
                    author = new { email = "maintainer@acme.com", date = RecentDate },
                    verification = new { verified = true }
                }
            }
        }),
        _ when url.Contains("/releases") =>
            $$"""
              [{"tag_name":"v1.0.0","body":"First release","published_at":"{{OlderDate}}","created_at":"{{OlderDate}}",
                "prerelease":false,"target_commitish":"main","immutable":true}]
              """,
        _ when url.Contains("/issues?") || url.Contains("/pulls?") => "[]",
        _ when url.Contains("/contributors") => """[{"login":"maintainer","contributions":50}]""",
        _ when url.Contains("/actions/runs") => """{"workflow_runs":[]}""",
        _ when url.Contains("/branches/") => """{"protected":true}""",
        _ => null
    };

    private string FileContent(string url)
    {
        string encodedPath = url.Split("/contents/")[1].Split('?')[0];
        return FileContentOf(Uri.UnescapeDataString(encodedPath));
    }

    private string FileContentOf(string path) =>
        Files.TryGetValue(path, out string text)
            ? JsonSerializer.Serialize(new { content = Convert.ToBase64String(Encoding.UTF8.GetBytes(text)) })
            : null;
}
