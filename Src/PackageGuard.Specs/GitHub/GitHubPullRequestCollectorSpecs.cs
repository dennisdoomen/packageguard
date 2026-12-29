using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Mockly;
using PackageGuard.Core.GitHub;
using PackageGuard.Core.Risk.Enrichment.GitHub;

namespace PackageGuard.Specs.GitHub;

[TestClass]
public class GitHubPullRequestCollectorSpecs
{
    [TestMethod]
    public async Task Counts_the_reviewers_of_a_pull_request_that_a_deleted_account_also_reviewed()
    {
        // Arrange
        var mock = new HttpMock();
        mock.ForGet("https://api.github.com/repos/acme/widget/pulls/9/reviews?*")
            .RespondsWithContent("""[{"user": null}, {"user": {"login": "reviewer"}}]""");

        mock.ForGet("https://api.github.com/repos/acme/widget/pulls?*").RespondsWithContent(
            """
            [{"number": 9, "author_association": "OWNER", "created_at": "2026-01-01T00:00:00Z",
              "merged_at": "2026-01-03T00:00:00Z"}]
            """);

        using var client = new GitHubApiClient(NullLogger.Instance, apiKey: null, responseCache: null, mock.GetMessageHandler());
        var collector = new GitHubPullRequestCollector(client, NullLogger.Instance);

        // Act
        GitHubPullRequestQualityData data = await collector.CollectAsync(GitHubRepositoryContexts.Widget());

        // Assert
        data.UniqueReviewerCount.Should().Be(1);
    }
}
