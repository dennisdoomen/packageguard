using System;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Mockly;
using PackageGuard.Core.GitHub;
using PackageGuard.Core.Risk.Enrichment.GitHub;

namespace PackageGuard.Specs.GitHub;

[TestClass]
public class GitHubIssueCollectorSpecs
{
    private const string IssuesUrl = "https://api.github.com/repos/acme/widget/issues";

    private static readonly GitHubRepositoryContext Repository =
        new("https://api.github.com/repos/acme/widget", "main", "acme", "widget", true, "", null);

    [TestMethod]
    public async Task Unavailable_comments_and_closed_issues_do_not_become_negative_results()
    {
        var mock = new HttpMock();
        mock.ForGet($"{IssuesUrl}/*/comments?*").RespondsWithStatus(HttpStatusCode.NotFound);
        mock.ForGet($"{IssuesUrl}?state=closed*").RespondsWithStatus(HttpStatusCode.NotFound);
        mock.RespondLikeGitHub(openBugIssueCount: 5);
        using var client = new GitHubApiClient(NullLogger.Instance, null, null, mock.GetMessageHandler());
        using GitHubRequestFailureScope scope = GitHubRequestFailureScope.Begin();

        GitHubIssueData result = await new GitHubIssueCollector(client).CollectAsync(Repository);

        scope.HasFailures.Should().BeFalse();
        result.OpenBugIssueCount.Should().Be(5);
        result.IssueResponseCoverage.Should().BeNull();
        result.TriageWithinSevenDaysRate.Should().BeNull();
        result.ClosedBugIssueCountLast90Days.Should().BeNull();
        result.ReopenedBugIssueCountLast90Days.Should().BeNull();
    }

    [TestMethod]
    public async Task Missing_issue_endpoint_leaves_counts_unknown_without_marking_the_request_as_failed()
    {
        var mock = new HttpMock();
        mock.ForGet($"{IssuesUrl}?*").RespondsWithStatus(HttpStatusCode.NotFound);
        using var client = new GitHubApiClient(NullLogger.Instance, null, null, mock.GetMessageHandler());
        using GitHubRequestFailureScope scope = GitHubRequestFailureScope.Begin();

        GitHubIssueData result = await new GitHubIssueCollector(client).CollectAsync(Repository);

        scope.HasFailures.Should().BeFalse();
        result.OpenBugIssueCount.Should().BeNull();
        result.ClosedBugIssueCountLast90Days.Should().BeNull();
    }

    [TestMethod]
    public async Task Missing_issue_timeline_leaves_reopened_count_unknown()
    {
        string closedAt = DateTimeOffset.UtcNow.ToString("O");
        var mock = new HttpMock();
        mock.ForGet($"{IssuesUrl}?state=open*").RespondsWithContent("[]");
        mock.ForGet($"{IssuesUrl}?state=closed*")
            .RespondsWithContent($$"""[{"number":1,"closed_at":"{{closedAt}}"}]""");
        mock.ForGet($"{IssuesUrl}/1/timeline?*").RespondsWithStatus(HttpStatusCode.NotFound);
        using var client = new GitHubApiClient(NullLogger.Instance, null, null, mock.GetMessageHandler());
        using GitHubRequestFailureScope scope = GitHubRequestFailureScope.Begin();

        GitHubIssueData result = await new GitHubIssueCollector(client).CollectAsync(Repository);

        scope.HasFailures.Should().BeFalse();
        result.ClosedBugIssueCountLast90Days.Should().Be(1);
        result.ReopenedBugIssueCountLast90Days.Should().BeNull();
    }

    [TestMethod]
    public async Task Forbidden_issue_endpoint_marks_the_request_as_failed_and_leaves_counts_unknown()
    {
        var mock = new HttpMock();
        mock.ForGet($"{IssuesUrl}?*").RespondsWithStatus(HttpStatusCode.Forbidden)
            .WithRateLimit(remaining: 4000);
        using var client = new GitHubApiClient(NullLogger.Instance, null, null, mock.GetMessageHandler());
        using GitHubRequestFailureScope scope = GitHubRequestFailureScope.Begin();

        GitHubIssueData result = await new GitHubIssueCollector(client).CollectAsync(Repository);

        scope.HasFailures.Should().BeTrue();
        result.OpenBugIssueCount.Should().BeNull();
    }

    [TestMethod]
    public async Task Malformed_issue_listing_marks_the_request_as_failed()
    {
        var mock = new HttpMock();
        mock.ForGet($"{IssuesUrl}?*").RespondsWithContent("{}");
        using var client = new GitHubApiClient(NullLogger.Instance, null, null, mock.GetMessageHandler());
        using GitHubRequestFailureScope scope = GitHubRequestFailureScope.Begin();

        GitHubIssueData result = await new GitHubIssueCollector(client).CollectAsync(Repository);

        scope.HasFailures.Should().BeTrue();
        result.OpenBugIssueCount.Should().BeNull();
    }

    [TestMethod]
    public async Task Small_open_issue_sample_does_not_produce_response_rates()
    {
        HttpMock mock = new HttpMock().RespondLikeGitHub(openBugIssueCount: 1);
        using var client = new GitHubApiClient(NullLogger.Instance, null, null, mock.GetMessageHandler());

        GitHubIssueData result = await new GitHubIssueCollector(client).CollectAsync(Repository);

        result.OpenBugIssueCount.Should().Be(1);
        result.IssueResponseCoverage.Should().BeNull();
        result.TriageWithinSevenDaysRate.Should().BeNull();
    }

    [TestMethod]
    public async Task Finds_the_first_maintainer_response_on_a_later_comment_page()
    {
        string firstPage = ManyEvents("""{"author_association":"NONE","created_at":"2026-01-01T12:00:00Z"}""");
        var mock = new HttpMock();
        mock.ForGet($"{IssuesUrl}/*/comments").WithQueryParam("page", "2")
            .RespondsWithContent("""[{"author_association":"MEMBER","created_at":"2026-01-02T00:00:00Z"}]""");

        mock.ForGet($"{IssuesUrl}/*/comments?*").RespondsWithContent(firstPage);
        mock.RespondLikeGitHub(openBugIssueCount: 5);
        using var client = new GitHubApiClient(NullLogger.Instance, null, null, mock.GetMessageHandler());

        GitHubIssueData result = await new GitHubIssueCollector(client).CollectAsync(Repository);

        result.IssueResponseCoverage.Should().Be(1);
        result.MedianIssueResponseDays.Should().Be(1);
        result.TriageWithinSevenDaysRate.Should().Be(1);
    }

    [TestMethod]
    public async Task Finds_reopen_events_on_a_later_timeline_page()
    {
        string closedAt = DateTimeOffset.UtcNow.ToString("O");
        string firstPage = ManyEvents("""{"event":"labeled"}""");
        var mock = new HttpMock();
        mock.ForGet($"{IssuesUrl}?state=closed*")
            .RespondsWithContent($$"""[{"number":1,"closed_at":"{{closedAt}}"}]""");
        mock.ForGet($"{IssuesUrl}/1/timeline").WithQueryParam("page", "2")
            .RespondsWithContent("""[{"event":"reopened"}]""");

        mock.ForGet($"{IssuesUrl}/1/timeline?*").RespondsWithContent(firstPage);
        mock.RespondLikeGitHub(openBugIssueCount: 0);
        using var client = new GitHubApiClient(NullLogger.Instance, null, null, mock.GetMessageHandler());

        GitHubIssueData result = await new GitHubIssueCollector(client).CollectAsync(Repository);

        result.ReopenedBugIssueCountLast90Days.Should().Be(1);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Missing_later_pages_leave_issue_metrics_unknown(bool timeline)
    {
        string closedAt = DateTimeOffset.UtcNow.ToString("O");
        string firstPage = timeline ? ManyEvents("""{"event":"labeled"}""")
            : ManyEvents("""{"author_association":"NONE","created_at":"2026-01-01T12:00:00Z"}""");
        string eventsUrl = $"{IssuesUrl}/*/{(timeline ? "timeline" : "comments")}";
        var mock = new HttpMock();
        mock.ForGet(eventsUrl).WithQueryParam("page", "2").RespondsWithStatus(HttpStatusCode.NotFound);
        mock.ForGet($"{eventsUrl}?*").RespondsWithContent(firstPage);
        if (timeline)
        {
            mock.ForGet($"{IssuesUrl}?state=closed*")
                .RespondsWithContent($$"""[{"number":1,"closed_at":"{{closedAt}}"}]""");
        }

        mock.RespondLikeGitHub(openBugIssueCount: 5);
        using var client = new GitHubApiClient(NullLogger.Instance, null, null, mock.GetMessageHandler());

        GitHubIssueData result = await new GitHubIssueCollector(client).CollectAsync(Repository);

        if (timeline)
        {
            result.ReopenedBugIssueCountLast90Days.Should().BeNull();
        }
        else
        {
            result.IssueResponseCoverage.Should().BeNull();
            result.TriageWithinSevenDaysRate.Should().BeNull();
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Issue_page_limit_leaves_the_affected_metric_unknown(bool timeline)
    {
        string closedAt = DateTimeOffset.UtcNow.ToString("O");
        string fullPage = timeline ? ManyEvents("""{"event":"labeled"}""")
            : ManyEvents("""{"author_association":"NONE","created_at":"2026-01-01T12:00:00Z"}""");
        string eventsUrl = $"{IssuesUrl}/*/{(timeline ? "timeline" : "comments")}";
        var mock = new HttpMock();
        mock.ForGet($"{eventsUrl}?*").RespondsWithContent(fullPage);
        if (timeline)
        {
            mock.ForGet($"{IssuesUrl}?state=closed*")
                .RespondsWithContent($$"""[{"number":1,"closed_at":"{{closedAt}}"}]""");
        }

        mock.RespondLikeGitHub(openBugIssueCount: 5);
        using var client = new GitHubApiClient(NullLogger.Instance, null, null, mock.GetMessageHandler());
        using GitHubRequestFailureScope scope = GitHubRequestFailureScope.Begin();

        GitHubIssueData result = await new GitHubIssueCollector(client).CollectAsync(Repository);

        if (timeline)
        {
            result.ReopenedBugIssueCountLast90Days.Should().BeNull();
            mock.Requests.Count(request => request.Path.EndsWith("/timeline")).Should().Be(10);
        }
        else
        {
            result.IssueResponseCoverage.Should().BeNull();
            mock.Requests.Count(request => request.Path.EndsWith("/comments")).Should().Be(50);
        }

        scope.HasFailures.Should().BeTrue();
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Malformed_issue_events_leave_the_affected_metric_unknown(bool timeline)
    {
        string closedAt = DateTimeOffset.UtcNow.ToString("O");
        string eventsUrl = $"{IssuesUrl}/*/{(timeline ? "timeline" : "comments")}";
        var mock = new HttpMock();
        mock.ForGet($"{eventsUrl}?*").RespondsWithContent("[{}]");
        if (timeline)
        {
            mock.ForGet($"{IssuesUrl}?state=closed*")
                .RespondsWithContent($$"""[{"number":1,"closed_at":"{{closedAt}}"}]""");
        }

        mock.RespondLikeGitHub(openBugIssueCount: 5);
        using var client = new GitHubApiClient(NullLogger.Instance, null, null, mock.GetMessageHandler());
        using GitHubRequestFailureScope scope = GitHubRequestFailureScope.Begin();

        GitHubIssueData result = await new GitHubIssueCollector(client).CollectAsync(Repository);

        if (timeline)
        {
            result.ReopenedBugIssueCountLast90Days.Should().BeNull();
        }
        else
        {
            result.IssueResponseCoverage.Should().BeNull();
        }

        scope.HasFailures.Should().BeTrue();
    }

    private static string ManyEvents(string item) => "[" + string.Join(",", Enumerable.Repeat(item, 100)) + "]";

    [TestMethod]
    public void Truncated_graphql_comments_do_not_count_as_unanswered()
    {
        var activity = new GitHubRepositoryActivity
        {
            OpenBugIssueCount = 5,
            OpenBugIssues = Enumerable.Range(0, 5)
                .Select(_ => new GitHubActivityIssue { CreatedAt = DateTimeOffset.UtcNow, AreCommentsComplete = false })
                .ToArray()
        };

        GitHubIssueData result = GitHubIssueCollector.BuildFromActivity(activity);

        result.IssueResponseCoverage.Should().BeNull();
        result.TriageWithinSevenDaysRate.Should().BeNull();
    }
}
