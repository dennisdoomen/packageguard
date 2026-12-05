using PackageGuard.Core.Risk.Enrichment.GitHub;

namespace PackageGuard.Specs.GitHub;

/// <summary>
/// Builds the repository contexts that the collector specs read from.
/// </summary>
internal static class GitHubRepositoryContexts
{
    /// <summary>
    /// Returns the context of the fake <c>acme/widget</c> repository, without a GraphQL snapshot so that the collectors
    /// read through REST.
    /// </summary>
    public static GitHubRepositoryContext Widget() => new(
        "https://api.github.com/repos/acme/widget",
        "main",
        "acme",
        "widget",
        OwnerIsOrganization: true,
        "https://github.com/acme/widget",
        OwnerCreatedAt: null);
}
