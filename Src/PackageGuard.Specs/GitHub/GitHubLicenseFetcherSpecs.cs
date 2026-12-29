using System;
using System.Net;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Mockly;
using PackageGuard.Core.CSharp.FetchingStrategies;
using PackageGuard.Core.GitHub;
using PackageGuard.Core.Package;

namespace PackageGuard.Specs.GitHub;

[TestClass]
public class GitHubLicenseFetcherSpecs
{
    private const string RepositoryUrl = "https://api.github.com/repos/acme/widget";
    private const string LicenseBody = """{"license":{"spdx_id":"MIT"}}""";

    [TestMethod]
    public async Task Resolves_the_spdx_identifier_of_a_github_repository()
    {
        // Arrange
        var mock = new HttpMock();
        mock.ForGet(RepositoryUrl).RespondsWithContent(LicenseBody);
        PackageInfo package = CreatePackage();

        // Act
        await FetchAsync(mock, package);

        // Assert
        package.License.Should().Be("MIT");
        package.LicenseEvidence.Should().Be(LicenseEvidence.Concluded);
    }

    [TestMethod]
    public async Task Treats_a_repository_without_an_asserted_license_as_unresolved()
    {
        // Arrange
        var mock = new HttpMock();
        mock.ForGet(RepositoryUrl).RespondsWithContent("""{"license":{"spdx_id":"NOASSERTION"}}""");

        PackageInfo package = CreatePackage();

        // Act
        await FetchAsync(mock, package);

        // Assert
        package.License.Should().BeNull();
    }

    [TestMethod]
    public async Task Retries_a_license_lookup_that_hits_the_secondary_rate_limit()
    {
        // Arrange
        var mock = new HttpMock();
        mock.ForGet(RepositoryUrl)
            .RespondsWithStatus(HttpStatusCode.Forbidden).WithHeader("retry-after", "0")
            .ThenRespondsWithContent(LicenseBody);

        PackageInfo package = CreatePackage();

        // Act
        await FetchAsync(mock, package);

        // Assert
        package.License.Should().Be("MIT", "the retry succeeded");
        mock.Requests.Count.Should().Be(2);
    }

    [TestMethod]
    public async Task Leaves_the_license_unresolved_once_the_rate_limit_budget_is_spent()
    {
        // Arrange
        var mock = new HttpMock();
        mock.ForGet("https://api.github.com/repos/*")
            .RespondsWithStatus(HttpStatusCode.Forbidden)
            .WithRateLimit(remaining: 0, resetsIn: TimeSpan.FromMinutes(45));

        using var client = new GitHubApiClient(NullLogger.Instance, apiKey: null, responseCache: null, mock.GetMessageHandler());
        var fetcher = new GitHubLicenseFetcher(NullLogger.Instance, client);

        // Act
        await fetcher.FetchLicenseAsync(CreatePackage());
        await fetcher.FetchLicenseAsync(CreatePackage("Contoso.Gadget", "https://github.com/contoso/gadget"));

        // Assert
        mock.Requests.Count.Should().Be(1, "the second package should not be attempted at all");
    }

    [TestMethod]
    public async Task Ignores_a_package_whose_repository_is_not_on_github()
    {
        // Arrange
        var mock = new HttpMock();
        mock.ForGet(RepositoryUrl).RespondsWithContent(LicenseBody);
        PackageInfo package = CreatePackage("Acme.Widget", "https://gitlab.com/acme/widget");

        // Act
        await FetchAsync(mock, package);

        // Assert
        package.License.Should().BeNull();
        mock.Requests.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Reads_the_license_from_the_repository_resource_that_risk_enrichment_needs_as_well()
    {
        // Arrange
        var mock = new HttpMock();
        mock.ForGet(RepositoryUrl).RespondsWithContent(LicenseBody);

        // Act
        await FetchAsync(mock, CreatePackage());

        // Assert
        mock.Requests.Should().ContainSingle().Which.Uri.Should().Be(new Uri(RepositoryUrl),
            "asking the dedicated license endpoint would spend a request on what this response already carries");
    }

    [TestMethod]
    public async Task Strips_the_git_suffix_from_a_repository_url()
    {
        // Arrange
        var mock = new HttpMock();
        mock.ForGet(RepositoryUrl).RespondsWithContent(LicenseBody);

        // Act
        await FetchAsync(mock, CreatePackage("Acme.Widget", "https://github.com/acme/widget.git"));

        // Assert
        mock.Requests.Should().ContainSingle().Which.Uri.Should().Be(new Uri(RepositoryUrl));
    }

    private static async Task FetchAsync(HttpMock mock, PackageInfo package)
    {
        using var client = new GitHubApiClient(NullLogger.Instance, apiKey: null, responseCache: null, mock.GetMessageHandler());
        var fetcher = new GitHubLicenseFetcher(NullLogger.Instance, client);
        await fetcher.FetchLicenseAsync(package);
    }

    private static PackageInfo CreatePackage(string name = "Acme.Widget",
        string repositoryUrl = "https://github.com/acme/widget") =>
        new()
        {
            Name = name,
            Version = "1.0.0",
            Source = "NuGet",
            RepositoryUrl = repositoryUrl
        };
}
