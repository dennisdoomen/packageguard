using System;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Mockly;
using PackageGuard.Core.GitHub;
using PackageGuard.Core.Risk.Enrichment.GitHub;

namespace PackageGuard.Specs.GitHub;

[TestClass]
public class GitHubCommitHealthCollectorSpecs
{
    [TestMethod]
    public async Task Counts_the_maintainers_of_a_listing_with_a_commit_whose_author_has_no_github_account()
    {
        // Arrange
        string recently = DateTimeOffset.UtcNow.AddDays(-10).ToString("O");
        string commits =
            """
              [
                {"author": {"login": "maintainer"}, "commit": {"author": {"email": "m@acme.org", "date": "RECENTLY"}}},
                {"author": null, "commit": {"author": {"email": "guest@acme.org", "date": "RECENTLY"}}}
              ]
              """.Replace("RECENTLY", recently);

        var mock = new HttpMock();
        mock.ForGet("https://api.github.com/repos/acme/widget/commits?*").RespondsWithContent(commits);
        using var client = new GitHubApiClient(NullLogger.Instance, apiKey: null, responseCache: null, mock.GetMessageHandler());
        var collector = new GitHubCommitHealthCollector(client);

        // Act
        GitHubCommitHealthData data = await collector.CollectAsync(GitHubRepositoryContexts.Widget());

        // Assert
        data.RecentMaintainerCount.Should().Be(2, "the commit without a GitHub account still has an author email");
    }
}
