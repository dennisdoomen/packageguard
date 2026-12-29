using System;
using Mockly;

namespace PackageGuard.Specs.GitHub;

/// <summary>
/// Adds the rate limit headers of the GitHub API to the responses of a mock.
/// </summary>
internal static class GitHubRateLimitExtensions
{
    /// <summary>
    /// Adds the <c>x-ratelimit-*</c> headers that GitHub reports its budget through.
    /// </summary>
    public static SequencedResponseBuilder WithRateLimit(this SequencedResponseBuilder response, int remaining,
        TimeSpan? resetsIn = null)
    {
        DateTimeOffset resetsAt = DateTimeOffset.UtcNow + (resetsIn ?? TimeSpan.FromMinutes(30));

        return response
            .WithHeader("x-ratelimit-limit", "5000")
            .WithHeader("x-ratelimit-remaining", remaining.ToString())
            .WithHeader("x-ratelimit-reset", resetsAt.ToUnixTimeSeconds().ToString());
    }
}
