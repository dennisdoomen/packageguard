namespace PackageGuard.Core.GitHub;

/// <summary>
/// The GraphQL queries that collect, in a handful of requests, the repository data that the REST API spreads over
/// one request per file, per issue and per pull request.
/// </summary>
internal static class GitHubGraphQlQuery
{
    /// <summary>
    /// Requests the owner's account age, the names in the repository root and in <c>.github/workflows</c>, the most
    /// recent commits on the default branch, and the most recent releases.
    /// </summary>
    /// <remarks>
    /// Over REST the same data costs a request for the owner, the root listing, the workflow listing, the commits and
    /// the releases. GraphQL charges a single request against its own budget, which leaves the REST budget for the
    /// data that GraphQL does not expose, such as the contributors and the workflow runs.
    /// </remarks>
    public const string RepositoryOverview =
        """
        query RepositoryOverview(
            $owner: String!,
            $name: String!,
            $commitSampleSize: Int!,
            $releaseSampleSize: Int!) {
          repository(owner: $owner, name: $name) {
            owner {
              ... on Organization { createdAt }
              ... on User { createdAt }
            }
            root: object(expression: "HEAD:") {
              ... on Tree { entries { name type } }
            }
            workflows: object(expression: "HEAD:.github/workflows") {
              ... on Tree { entries { name type } }
            }
            defaultBranchRef {
              target {
                ... on Commit {
                  history(first: $commitSampleSize) {
                    nodes {
                      authoredDate
                      author {
                        email
                        user { login }
                      }
                      signature { isValid }
                    }
                  }
                }
              }
            }
            releases(first: $releaseSampleSize, orderBy: {field: CREATED_AT, direction: DESC}) {
              nodes {
                tagName
                description
                publishedAt
                createdAt
                isPrerelease
                immutable
              }
            }
          }
        }
        """;

    /// <summary>
    /// Builds a query that reads the text of <paramref name="fileCount"/> files on the default branch, passed as the
    /// variables <c>$f0</c>, <c>$f1</c> and so on, and the date of the last commit to each of
    /// <paramref name="historyCount"/> paths, passed as <c>$h0</c>, <c>$h1</c> and so on.
    /// </summary>
    /// <remarks>
    /// The paths travel as variables rather than as part of the query text, so a file name never needs escaping. A file
    /// that does not exist comes back as <c>null</c>.
    /// </remarks>
    public static string RepositoryFiles(int fileCount, int historyCount)
    {
        int[] files = Enumerable.Range(0, fileCount).ToArray();
        int[] histories = Enumerable.Range(0, historyCount).ToArray();

        string declarations = string.Concat(
            files.Select(index => $", $f{index}: String!").Concat(histories.Select(index => $", $h{index}: String!")));

        string fileSelections = string.Concat(files.Select(index =>
            $" f{index}: object(expression: $f{index}) {{ ... on Blob {{ text }} }}"));

        string historySelections = string.Concat(histories.Select(index =>
            $" h{index}: history(first: 1, path: $h{index}) {{ nodes {{ committedDate }} }}"));

        // A selection set cannot be empty, so the commit history is only asked for when there is a path to ask about.
        string historyBlock = historySelections.Length > 0
            ? $" defaultBranchRef {{ target {{ ... on Commit {{{historySelections} }} }} }}"
            : string.Empty;

        return $"query RepositoryFiles($owner: String!, $name: String!{declarations}) " +
               $"{{ repository(owner: $owner, name: $name) {{{fileSelections}{historyBlock} }} }}";
    }

    /// <summary>
    /// Requests the open bug issues with their first comments, the recently closed bug issues with their reopen
    /// events, and the recently merged pull requests with their reviews.
    /// </summary>
    /// <remarks>
    /// Over REST the same data costs one request for each issue's comments, each closed issue's timeline, and each
    /// pull request's reviews: well over a hundred requests for an active repository. GraphQL charges a single
    /// request against a separate 5000-point-per-hour budget.
    /// </remarks>
    public const string RepositoryActivity =
        """
        query RepositoryActivity(
            $owner: String!,
            $name: String!,
            $issueSampleSize: Int!,
            $closedIssueSampleSize: Int!) {
          repository(owner: $owner, name: $name) {
            openBugIssues: issues(
                states: OPEN,
                labels: ["bug"],
                first: $issueSampleSize,
                orderBy: {field: CREATED_AT, direction: DESC}) {
              totalCount
              nodes {
                number
                createdAt
                labels(first: 20) { nodes { name } }
                comments(first: 30) {
                  totalCount
                  nodes {
                    createdAt
                    authorAssociation
                  }
                }
              }
            }
            closedBugIssues: issues(
                states: CLOSED,
                labels: ["bug"],
                first: $closedIssueSampleSize,
                orderBy: {field: UPDATED_AT, direction: DESC}) {
              nodes {
                number
                closedAt
                timelineItems(itemTypes: [REOPENED_EVENT], first: 1) {
                  totalCount
                }
              }
            }
            pullRequests(
                states: [MERGED, CLOSED],
                first: 100,
                orderBy: {field: UPDATED_AT, direction: DESC}) {
              nodes {
                number
                createdAt
                mergedAt
                authorAssociation
                reviews(first: 50) {
                  nodes {
                    author { login }
                  }
                }
              }
            }
          }
        }
        """;
}
