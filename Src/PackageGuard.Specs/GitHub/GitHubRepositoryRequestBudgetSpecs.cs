using System;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Mockly;
using PackageGuard.Core.CSharp.FetchingStrategies;
using PackageGuard.Core.GitHub;
using PackageGuard.Core.Package;
using PackageGuard.Core.Risk.Enrichment;

namespace PackageGuard.Specs.GitHub;

[TestClass]
[DoNotParallelize]
public class GitHubRepositoryRequestBudgetSpecs
{
    [TestInitialize]
    public void ClearSharedState() => GitHubRepositoryRiskEnricher.ClearCache();

    [TestCleanup]
    public void ClearSharedStateAfterwards() => GitHubRepositoryRiskEnricher.ClearCache();

    [TestMethod]
    public async Task Lists_the_closed_pull_requests_only_once()
    {
        // Arrange
        HttpMock mock = new HttpMock().RespondLikeGitHub();
        using var client = new GitHubApiClient(NullLogger.Instance, apiKey: null, responseCache: null, mock.GetMessageHandler());
        var enricher = new GitHubRepositoryRiskEnricher(NullLogger.Instance, client);

        // Act
        await enricher.EnrichAsync(CreatePackage());

        // Assert
        mock.Requests.Where(request => request.Path.EndsWith("/pulls")).Should().HaveCount(1,
            "the merge-time and review metrics come out of the same listing");
    }

    [TestMethod]
    public async Task Does_not_probe_for_a_security_policy_that_the_root_listing_rules_out()
    {
        // Arrange
        HttpMock mock = new HttpMock().RespondLikeGitHub();
        using var client = new GitHubApiClient(NullLogger.Instance, apiKey: null, responseCache: null, mock.GetMessageHandler());
        var enricher = new GitHubRepositoryRiskEnricher(NullLogger.Instance, client);

        // Act
        await enricher.EnrichAsync(CreatePackage());

        // Assert
        mock.Requests.Should().NotContain(request => request.Path.Contains("SECURITY"),
            "the repository root holds neither SECURITY.md nor a .github directory");
    }

    [TestMethod]
    public async Task Reads_the_comments_of_at_most_a_sample_of_the_open_bug_issues()
    {
        // Arrange
        HttpMock mock = new HttpMock().RespondLikeGitHub(openBugIssueCount: 80);
        using var client = new GitHubApiClient(NullLogger.Instance, apiKey: null, responseCache: null, mock.GetMessageHandler());
        var enricher = new GitHubRepositoryRiskEnricher(NullLogger.Instance, client);

        // Act
        await enricher.EnrichAsync(CreatePackage());

        // Assert
        mock.Requests.Where(request => request.Path.EndsWith("/comments"))
            .Should().HaveCount(20, "reading every one of the 80 issues would cost 80 requests");
    }

    [TestMethod]
    public async Task Reads_the_repository_license_and_its_risk_metadata_from_a_single_response()
    {
        // Arrange
        HttpMock mock = new HttpMock().RespondLikeGitHub();
        using var client = new GitHubApiClient(NullLogger.Instance, apiKey: null, responseCache: null, mock.GetMessageHandler());
        var licenseFetcher = new GitHubLicenseFetcher(NullLogger.Instance, client);
        var enricher = new GitHubRepositoryRiskEnricher(NullLogger.Instance, client);
        PackageInfo package = CreatePackage();

        // Act
        await licenseFetcher.FetchLicenseAsync(package);
        await enricher.EnrichAsync(package);

        // Assert
        package.License.Should().Be("MIT");
        mock.Requests.Count(request => request.Path == "/repos/acme/widget").Should().Be(1);
    }

    [TestMethod]
    public async Task Looks_up_the_repository_of_several_packages_from_the_same_repository_only_once()
    {
        // Arrange
        HttpMock mock = new HttpMock().RespondLikeGitHub();
        using var client = new GitHubApiClient(NullLogger.Instance, apiKey: null, responseCache: null, mock.GetMessageHandler());
        var licenseFetcher = new GitHubLicenseFetcher(NullLogger.Instance, client);

        // Act
        await licenseFetcher.FetchLicenseAsync(CreatePackage("Acme.Widget.Core"));
        await licenseFetcher.FetchLicenseAsync(CreatePackage("Acme.Widget.Abstractions"));
        await licenseFetcher.FetchLicenseAsync(CreatePackage("Acme.Widget.Extensions"));

        // Assert
        mock.Requests.Count.Should().Be(1, "all three packages share one repository");
    }

    [TestMethod]
    public async Task Collects_the_issue_and_review_detail_in_a_single_graphql_request_when_a_token_is_configured()
    {
        // Arrange
        var graphQlRequests = new RequestCollection();
        HttpMock mock = new HttpMock().RespondLikeGitHub(openBugIssueCount: 80);
        mock.ForPost("https://api.github.com/graphql")
            .CollectingRequestsIn(graphQlRequests)
            .RespondsWithContent(FakeGitHub.RepositoryActivity);

        using var client = new GitHubApiClient(NullLogger.Instance, "secret-token", responseCache: null,
            mock.GetMessageHandler());
        var enricher = new GitHubRepositoryRiskEnricher(NullLogger.Instance, client);

        // Act
        await enricher.EnrichAsync(CreatePackage());

        // Assert
        graphQlRequests.Should().ContainSingle(request => request.Body.Contains("query RepositoryActivity"));
        mock.Requests.Should().NotContain(request => request.Path.EndsWith("/comments"));
        mock.Requests.Should().NotContain(request => request.Path.EndsWith("/reviews"));
        mock.Requests.Should().NotContain(request => request.Path.EndsWith("/timeline"));
        mock.Requests.Should().NotContain(request => request.Path.EndsWith("/pulls"));
        mock.Requests.Should().NotContain(request => request.Path.EndsWith("/issues"));
    }

    [TestMethod]
    public async Task Falls_back_to_the_rest_api_when_the_graphql_query_fails()
    {
        // Arrange
        HttpMock mock = new HttpMock().RespondLikeGitHub();
        mock.ForPost("https://api.github.com/graphql")
            .RespondsWithContent("""{"errors":[{"message":"Bad credentials"}]}""");

        using var client = new GitHubApiClient(NullLogger.Instance, "secret-token", responseCache: null,
            mock.GetMessageHandler());
        var enricher = new GitHubRepositoryRiskEnricher(NullLogger.Instance, client);

        // Act
        await enricher.EnrichAsync(CreatePackage());

        // Assert
        mock.Requests.Should().Contain(request => request.Path.EndsWith("/issues") && request.Query.StartsWith("?state=open"));
        mock.Requests.Should().Contain(request => request.Path.EndsWith("/pulls"));
    }

    private static PackageInfo CreatePackage(string name = "Acme.Widget") =>
        new()
        {
            Name = name,
            Version = "1.0.0",
            Source = "NuGet",
            RepositoryUrl = "https://github.com/acme/widget"
        };
}

/// <summary>
/// Answers the GitHub REST endpoints the risk enricher reads, with just enough shape to be parsed.
/// </summary>
internal static class FakeGitHub
{
    /// <summary>
    /// Adds a plausible response for every endpoint the enricher reads, and a 404 for anything it should not ask for.
    /// Responses that were already configured take precedence.
    /// </summary>
    public static HttpMock RespondLikeGitHub(this HttpMock mock, int openBugIssueCount = 3)
    {
        // Mockly answers with a 404 when no response is configured for a request.
        mock.FailOnUnexpectedCalls = false;

        mock.ForGet("https://api.github.com/orgs/acme").RespondsWithContent("""{"created_at":"2015-01-01T00:00:00Z"}""");
        mock.ForGet(ApiRoot).RespondsWithContent(Repository);
        mock.ForGet($"{ApiRoot}/contents?ref=*").RespondsWithContent(RootContents);
        mock.ForGet($"{ApiRoot}/issues?state=open*").RespondsWithContent(OpenIssues(openBugIssueCount));
        mock.ForGet($"{ApiRoot}/issues?state=closed*").RespondsWithContent("[]");
        mock.ForGet($"{ApiRoot}/issues/*/comments?*").RespondsWithContent("[]");
        mock.ForGet($"{ApiRoot}/pulls?*").RespondsWithContent(ClosedPullRequests);
        mock.ForGet($"{ApiRoot}/pulls/*/reviews?*").RespondsWithContent("[]");
        mock.ForGet($"{ApiRoot}/contributors?*").RespondsWithContent("""[{"login":"maintainer","contributions":50}]""");
        mock.ForGet($"{ApiRoot}/commits?*").RespondsWithContent("[]");
        mock.ForGet($"{ApiRoot}/releases?*").RespondsWithContent("[]");
        mock.ForGet($"{ApiRoot}/actions/runs?*").RespondsWithContent("""{"workflow_runs":[]}""");
        mock.ForGet($"{ApiRoot}/branches/*").RespondsWithContent("""{"protected":true}""");
        mock.ForGet($"{ApiRoot}/readme").RespondsWithContent("""{"content":""}""");

        return mock;
    }

    private const string ApiRoot = "https://api.github.com/repos/acme/widget";

    /// <summary>
    /// A GraphQL response carrying the issue and pull request activity of the fake repository.
    /// </summary>
    public const string RepositoryActivity =
        """
        {
          "data": {
            "repository": {
              "openBugIssues": {
                "totalCount": 80,
                "nodes": [
                  {
                    "number": 1,
                    "createdAt": "2026-01-01T00:00:00Z",
                    "labels": {"nodes": [{"name": "bug"}]},
                    "comments": {"nodes": [{"createdAt": "2026-01-02T00:00:00Z", "authorAssociation": "OWNER"}]}
                  }
                ]
              },
              "closedBugIssues": {"nodes": []},
              "pullRequests": {
                "nodes": [
                  {
                    "number": 9,
                    "createdAt": "2026-01-01T00:00:00Z",
                    "mergedAt": "2026-01-03T00:00:00Z",
                    "authorAssociation": "OWNER",
                    "reviews": {"nodes": [{"author": {"login": "reviewer"}}]}
                  }
                ]
              }
            }
          }
        }
        """;

    private const string Repository =
        """
        {
          "name": "widget",
          "default_branch": "main",
          "html_url": "https://github.com/acme/widget",
          "owner": {"login": "acme", "type": "Organization"},
          "license": {"spdx_id": "MIT"}
        }
        """;

    private const string RootContents =
        """
        [
          {"name": "README.md"},
          {"name": "src"}
        ]
        """;

    private const string ClosedPullRequests =
        """
        [
          {"number": 9, "created_at": "2026-01-01T00:00:00Z", "merged_at": "2026-01-03T00:00:00Z",
           "author_association": "OWNER"}
        ]
        """;

    private static string OpenIssues(int count) =>
        "[" + string.Join(",", Enumerable.Range(1, count).Select(number =>
            $$"""
              {"number": {{number}}, "created_at": "2026-01-01T00:00:00Z", "labels": [],
               "comments_url": "https://api.github.com/repos/acme/widget/issues/{{number}}/comments"}
              """)) + "]";
}
