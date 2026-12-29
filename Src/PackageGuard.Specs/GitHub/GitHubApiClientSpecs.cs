using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Mockly;
using PackageGuard.Core.GitHub;

namespace PackageGuard.Specs.GitHub;

[TestClass]
public class GitHubApiClientSpecs
{
    private const string Url = "https://api.github.com/repos/acme/widget";

    [TestMethod]
    public async Task Returns_the_parsed_response_of_a_successful_request()
    {
        // Arrange
        var mock = new HttpMock();
        mock.ForGet(Url).RespondsWithContent("""{"name":"widget"}""");
        using var client = new GitHubApiClient(NullLogger.Instance, apiKey: null, responseCache: null, mock.GetMessageHandler());

        // Act
        using JsonDocument document = await client.GetJsonAsync(Url);

        // Assert
        document!.RootElement.GetProperty("name").GetString().Should().Be("widget");
    }

    [TestMethod]
    public async Task Retries_a_request_that_hits_the_secondary_rate_limit()
    {
        // Arrange
        var mock = new HttpMock();
        mock.ForGet(Url)
            .RespondsWithStatus(HttpStatusCode.Forbidden).WithHeader("retry-after", "0")
            .ThenRespondsWithContent("""{"name":"widget"}""");

        using var client = new GitHubApiClient(NullLogger.Instance, apiKey: null, responseCache: null, mock.GetMessageHandler());

        // Act
        using JsonDocument document = await client.GetJsonAsync(Url);

        // Assert
        document.Should().NotBeNull();
        mock.Requests.Count.Should().Be(2);
    }

    [TestMethod]
    public async Task Retries_a_403_that_carries_neither_a_retry_after_nor_an_exhausted_budget_header()
    {
        // Arrange
        var mock = new HttpMock();
        mock.ForGet(Url)
            .RespondsWithStatus(HttpStatusCode.Forbidden).WithRateLimit(remaining: 3000)
            .ThenRespondsWithContent("""{"name":"widget"}""");

        using var client = new GitHubApiClient(NullLogger.Instance, apiKey: null, responseCache: null, mock.GetMessageHandler());

        // Act
        using JsonDocument document = await client.GetJsonAsync(Url);

        // Assert
        document.Should().NotBeNull(
            "a 403 without those headers is still GitHub's secondary rate limit, not a permission failure");
        mock.Requests.Count.Should().Be(2);
    }

    [TestMethod]
    public async Task Stops_requesting_once_the_budget_is_spent_and_the_reset_is_far_away()
    {
        // Arrange
        var mock = new HttpMock();
        mock.ForGet("https://api.github.com/repos/*")
            .RespondsWithStatus(HttpStatusCode.Forbidden)
            .WithRateLimit(remaining: 0, resetsIn: TimeSpan.FromMinutes(45));

        using var client = new GitHubApiClient(NullLogger.Instance, apiKey: null, responseCache: null, mock.GetMessageHandler());

        // Act
        using JsonDocument first = await client.GetJsonAsync(Url);
        using JsonDocument second = await client.GetJsonAsync("https://api.github.com/repos/acme/gadget");

        // Assert
        first.Should().BeNull("the budget was spent");
        second.Should().BeNull("no further requests should be attempted");
        client.IsExhausted.Should().BeTrue();
        mock.Requests.Count.Should().Be(1, "the second URL should never reach the network");
    }

    [TestMethod]
    public async Task Skips_optional_requests_once_the_budget_drops_into_the_reserve()
    {
        // Arrange
        var mock = new HttpMock();
        mock.ForGet("https://api.github.com/repos/*").RespondsWithContent("{}").WithRateLimit(remaining: 12);

        using var client = new GitHubApiClient(NullLogger.Instance, apiKey: null, responseCache: null, mock.GetMessageHandler());
        await client.GetJsonAsync(Url);

        // Act
        using JsonDocument optional = await client.GetJsonAsync("https://api.github.com/repos/acme/widget/issues/1/timeline",
            GitHubRequestImportance.Optional);

        using JsonDocument essential = await client.GetJsonAsync("https://api.github.com/repos/acme/gadget");

        // Assert
        optional.Should().BeNull("optional signals make way for the packages still to be scanned");
        essential.Should().NotBeNull("essential requests keep going while the budget allows any request");
        mock.Requests.Count.Should().Be(2);
    }

    [TestMethod]
    public async Task Does_not_report_an_optional_request_skipped_to_save_the_budget_as_a_failure()
    {
        // Arrange
        var mock = new HttpMock();
        mock.ForGet("https://api.github.com/repos/*").RespondsWithContent("{}").WithRateLimit(remaining: 12);

        using var client = new GitHubApiClient(NullLogger.Instance, apiKey: null, responseCache: null, mock.GetMessageHandler());
        await client.GetJsonAsync(Url);

        using GitHubRequestFailureScope failures = GitHubRequestFailureScope.Begin();

        // Act
        using JsonDocument optional = await client.GetJsonAsync("https://api.github.com/repos/acme/widget/issues/1/timeline",
            GitHubRequestImportance.Optional);

        // Assert
        optional.Should().BeNull();
        failures.HasFailures.Should().BeFalse("dropping refinements when the budget runs low is by design");
    }

    [TestMethod]
    public async Task Reports_an_essential_request_that_the_spent_budget_prevents_as_a_failure()
    {
        // Arrange
        var mock = new HttpMock();
        mock.ForGet("https://api.github.com/repos/*")
            .RespondsWithStatus(HttpStatusCode.Forbidden)
            .WithRateLimit(remaining: 0, resetsIn: TimeSpan.FromMinutes(45));

        using var client = new GitHubApiClient(NullLogger.Instance, apiKey: null, responseCache: null, mock.GetMessageHandler());
        await client.GetJsonAsync(Url);

        using GitHubRequestFailureScope failures = GitHubRequestFailureScope.Begin();

        // Act
        using JsonDocument essential = await client.GetJsonAsync("https://api.github.com/repos/acme/gadget");

        // Assert
        essential.Should().BeNull();
        failures.HasFailures.Should().BeTrue();
    }

    [TestMethod]
    public async Task Serves_a_repeated_request_from_the_response_it_already_received()
    {
        // Arrange
        var mock = new HttpMock();
        mock.ForGet(Url).RespondsWithContent("""{"name":"widget"}""");
        var cache = new GitHubResponseCache(NullLogger.Instance);
        using var client = new GitHubApiClient(NullLogger.Instance, apiKey: null, cache, mock.GetMessageHandler());
        await client.GetJsonAsync(Url);

        // Act
        using JsonDocument repeated = await client.GetJsonAsync(Url);

        // Assert
        repeated.Should().NotBeNull();
        repeated!.RootElement.GetProperty("name").GetString().Should().Be("widget");
        mock.Requests.Count.Should().Be(1, "GitHub data does not change over the course of a single run");
    }

    [TestMethod]
    public async Task Keeps_only_the_properties_the_caller_reads()
    {
        // Arrange
        var mock = new HttpMock();
        mock.ForGet(Url).RespondsWithContent(
            """[{"sha":"abc","author":{"login":"jane","avatar_url":"x"},"commit":{"message":"m","author":{"date":"2026-01-01T00:00:00Z"}}}]""");

        using var client = new GitHubApiClient(NullLogger.Instance, apiKey: null, responseCache: null, mock.GetMessageHandler());

        // Act
        using JsonDocument document = await client.GetJsonAsync(Url,
            fields: GitHubResponseFields.Of("author.login", "commit.author.date"));

        // Assert
        document!.RootElement.GetRawText().Should().Be(
            """[{"author":{"login":"jane"},"commit":{"author":{"date":"2026-01-01T00:00:00Z"}}}]""");
    }

    [TestMethod]
    public async Task Fetches_a_body_again_when_it_was_cached_for_other_properties()
    {
        // Arrange
        var mock = new HttpMock();
        mock.ForGet(Url)
            .RespondsWithContent("""{"name":"widget","html_url":"https://github.com/acme/widget"}""")
            .WithHeader("ETag", "\"abc123\"");

        var cache = new GitHubResponseCache(NullLogger.Instance);
        using var client = new GitHubApiClient(NullLogger.Instance, apiKey: null, cache, mock.GetMessageHandler());
        await client.GetJsonAsync(Url, fields: GitHubResponseFields.Of("name"));

        // Act
        using JsonDocument document = await client.GetJsonAsync(Url, fields: GitHubResponseFields.Of("name", "html_url"));

        // Assert
        document!.RootElement.GetProperty("html_url").GetString().Should().Be("https://github.com/acme/widget");
        mock.Requests.Last().Headers.IfNoneMatch.Should().BeEmpty(
            "a 304 would hand back the cached body, which lacks the property");
    }

    [TestMethod]
    public async Task Revalidates_a_persisted_body_with_a_conditional_request_on_a_later_run()
    {
        // Arrange
        string cacheFilePath = Path.Combine(Path.GetTempPath(), $"packageguard-{Guid.NewGuid():N}.bin");
        var firstRunMock = new HttpMock();
        firstRunMock.ForGet(Url).RespondsWithContent("""{"name":"widget"}""").WithHeader("ETag", "\"abc123\"");

        var firstRunCache = new GitHubResponseCache(NullLogger.Instance);
        using (var firstRunClient = new GitHubApiClient(NullLogger.Instance, null, firstRunCache,
                   firstRunMock.GetMessageHandler()))
        {
            await firstRunClient.GetJsonAsync(Url);
        }

        await firstRunCache.SaveAsync(cacheFilePath);

        var laterRunCache = new GitHubResponseCache(NullLogger.Instance);
        await laterRunCache.LoadAsync(cacheFilePath);

        var laterRunMock = new HttpMock();
        laterRunMock.ForGet(Url).RespondsWithStatus(HttpStatusCode.NotModified);
        using var laterRunClient = new GitHubApiClient(NullLogger.Instance, null, laterRunCache,
            laterRunMock.GetMessageHandler());

        try
        {
            // Act
            using JsonDocument revalidated = await laterRunClient.GetJsonAsync(Url);

            // Assert
            revalidated.Should().NotBeNull();
            revalidated!.RootElement.GetProperty("name").GetString().Should().Be("widget");
            laterRunMock.Requests.Should().ContainSingle().Which.Headers.IfNoneMatch.ToString().Should().Be("\"abc123\"");
        }
        finally
        {
            File.Delete(cacheFilePath);
        }
    }

    [TestMethod]
    public async Task Does_not_rewrite_the_persisted_cache_when_revalidation_finds_nothing_changed()
    {
        // Arrange
        string firstCacheFilePath = Path.Combine(Path.GetTempPath(), $"packageguard-{Guid.NewGuid():N}.bin");
        string secondCacheFilePath = Path.Combine(Path.GetTempPath(), $"packageguard-{Guid.NewGuid():N}.bin");

        var firstRunMock = new HttpMock();
        firstRunMock.ForGet(Url).RespondsWithContent("""{"name":"widget"}""").WithHeader("ETag", "\"abc123\"");

        var firstRunCache = new GitHubResponseCache(NullLogger.Instance);
        using (var firstRunClient = new GitHubApiClient(NullLogger.Instance, null, firstRunCache,
                   firstRunMock.GetMessageHandler()))
        {
            await firstRunClient.GetJsonAsync(Url);
        }

        await firstRunCache.SaveAsync(firstCacheFilePath);

        var laterRunCache = new GitHubResponseCache(NullLogger.Instance);
        await laterRunCache.LoadAsync(firstCacheFilePath);

        var laterRunMock = new HttpMock();
        laterRunMock.ForGet(Url).RespondsWithStatus(HttpStatusCode.NotModified);

        try
        {
            // Act
            using (var laterRunClient = new GitHubApiClient(NullLogger.Instance, null, laterRunCache,
                       laterRunMock.GetMessageHandler()))
            {
                await laterRunClient.GetJsonAsync(Url);
            }

            await laterRunCache.SaveAsync(secondCacheFilePath);

            // Assert
            byte[] firstRunBytes = await File.ReadAllBytesAsync(firstCacheFilePath);
            byte[] laterRunBytes = await File.ReadAllBytesAsync(secondCacheFilePath);
            laterRunBytes.Should().Equal(firstRunBytes,
                "revalidating an entry that turned out to be unchanged should not alter the persisted cache");
        }
        finally
        {
            File.Delete(firstCacheFilePath);
            File.Delete(secondCacheFilePath);
        }
    }

    [TestMethod]
    public async Task Remembers_that_a_resource_does_not_exist()
    {
        // Arrange
        var mock = new HttpMock();
        mock.ForGet(Url).RespondsWithStatus(HttpStatusCode.NotFound);
        var cache = new GitHubResponseCache(NullLogger.Instance);
        using var client = new GitHubApiClient(NullLogger.Instance, apiKey: null, cache, mock.GetMessageHandler());

        // Act
        await client.GetJsonAsync(Url);
        await client.GetJsonAsync(Url);

        // Assert
        mock.Requests.Count.Should().Be(1, "a known-missing resource should not be probed again");
    }

    [TestMethod]
    public async Task Does_not_report_a_missing_resource_as_a_failure()
    {
        // Arrange
        var mock = new HttpMock();
        mock.ForGet(Url).RespondsWithStatus(HttpStatusCode.NotFound);
        using var client = new GitHubApiClient(NullLogger.Instance, apiKey: null, responseCache: null, mock.GetMessageHandler());

        using GitHubRequestFailureScope failures = GitHubRequestFailureScope.Begin();

        // Act
        using JsonDocument document = await client.GetJsonAsync(Url);

        // Assert
        document.Should().BeNull();
        failures.HasFailures.Should().BeFalse("a repository that does not exist or is not accessible is not an unanswered request");
    }

    [TestMethod]
    public async Task Keeps_the_number_of_concurrent_requests_below_the_secondary_rate_limit()
    {
        // Arrange
        int concurrentRequestCount = 0;
        var observedConcurrency = new ConcurrentQueue<int>();

        var mock = new HttpMock();
        mock.ForGet("https://api.github.com/repos/acme/widget/pulls/*").RespondsWith(async _ =>
        {
            observedConcurrency.Enqueue(Interlocked.Increment(ref concurrentRequestCount));
            await Task.Yield();
            Interlocked.Decrement(ref concurrentRequestCount);

            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") };
        });

        using var client = new GitHubApiClient(NullLogger.Instance, apiKey: null, responseCache: null, mock.GetMessageHandler());

        Task<JsonDocument>[] requests = Enumerable.Range(0, 60)
            .Select(index => client.GetJsonAsync($"https://api.github.com/repos/acme/widget/pulls/{index}"))
            .ToArray();

        // Act
        JsonDocument[] responses = await Task.WhenAll(requests);

        // Assert
        mock.Requests.Count.Should().Be(60);
        observedConcurrency.Max().Should().BeLessThanOrEqualTo(8);

        foreach (JsonDocument response in responses)
        {
            response.Dispose();
        }
    }

    [TestMethod]
    public async Task Sends_the_configured_token_as_a_bearer_credential()
    {
        // Arrange
        var mock = new HttpMock();
        mock.ForGet(Url).RespondsWithContent("{}");
        using var client = new GitHubApiClient(NullLogger.Instance, "secret-token", responseCache: null,
            mock.GetMessageHandler());

        // Act
        await client.GetJsonAsync(Url);

        // Assert
        mock.Requests.Should().ContainSingle().Which.Headers.Authorization!.ToString().Should().Be("Bearer secret-token");
    }

    [TestMethod]
    public async Task Sends_the_token_along_when_github_redirects_a_moved_repository()
    {
        // Arrange
        const string movedUrl = "https://api.github.com/repositories/42";
        var mock = new HttpMock();
        mock.ForGet(Url).RespondsWithStatus(HttpStatusCode.MovedPermanently).WithHeader("Location", movedUrl);
        mock.ForGet(movedUrl).RespondsWithContent("""{"name":"widget"}""");

        using var client = new GitHubApiClient(NullLogger.Instance, "secret-token", responseCache: null,
            mock.GetMessageHandler());

        // Act
        using JsonDocument document = await client.GetJsonAsync(Url);

        // Assert
        document!.RootElement.GetProperty("name").GetString().Should().Be("widget");
        mock.Requests.Should().HaveCount(2).And.OnlyContain(request =>
            request.Headers.Authorization != null && request.Headers.Authorization.Parameter == "secret-token");
    }

    [TestMethod]
    public async Task Does_not_follow_a_redirect_to_another_host()
    {
        // Arrange
        var mock = new HttpMock();
        mock.ForGet(Url)
            .RespondsWithStatus(HttpStatusCode.MovedPermanently)
            .WithHeader("Location", "https://example.com/repos/acme/widget");

        using var client = new GitHubApiClient(NullLogger.Instance, "secret-token", responseCache: null,
            mock.GetMessageHandler());

        // Act
        using JsonDocument document = await client.GetJsonAsync(Url);

        // Assert
        document.Should().BeNull();
        mock.Requests.Should().ContainSingle().Which.Uri.Should().Be(new Uri(Url));
    }
}
