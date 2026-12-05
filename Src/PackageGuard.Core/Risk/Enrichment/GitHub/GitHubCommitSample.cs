namespace PackageGuard.Core.Risk.Enrichment.GitHub;

/// <summary>
/// The parts of a commit that the maintainer activity and commit verification metrics are computed from.
/// </summary>
/// <param name="AuthorIdentity">
/// The GitHub login of the author, or the author's email address when the commit is not linked to an account.
/// </param>
/// <param name="AuthoredAt">The moment the commit was authored, if known.</param>
/// <param name="IsVerified">Indicates whether GitHub verified the commit's signature, if known.</param>
internal sealed record GitHubCommitSample(string? AuthorIdentity, DateTimeOffset? AuthoredAt, bool? IsVerified);
