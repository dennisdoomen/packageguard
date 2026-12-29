using System;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Mockly;
using PackageGuard.Core.GitHub;
using PackageGuard.Core.Risk.Enrichment.GitHub;

namespace PackageGuard.Specs.GitHub;

[TestClass]
public class GitHubWorkflowFileCollectorSpecs
{
    private const string WorkflowsUrl = "https://api.github.com/repos/acme/widget/contents/.github/workflows";

    private const string SharedWorkflowUrl =
        "https://api.github.com/repos/other/shared/contents/.github/workflows/build.yml?*";

    private static readonly GitHubRepositoryContext Repository =
        new("https://api.github.com/repos/acme/widget", "main", "acme", "widget", true, "", null);

    [TestMethod]
    public async Task Follows_cross_repository_and_local_workflows_without_following_cycles()
    {
        HttpMock mock = CreateMockOfCallingWorkflow();
        mock.ForGet(SharedWorkflowUrl).RespondsWithContent(Workflow(
            "jobs:\n  build:\n    runs-on: [ubuntu-latest, windows-latest, macos-latest]\n" +
            "    steps:\n      - run: dotnet test\n  next:\n    uses: ./.github/workflows/build.yml\n"));

        using var client = new GitHubApiClient(NullLogger.Instance, null, null, mock.GetMessageHandler());
        var collector = new GitHubWorkflowFileCollector(client);

        Tracked<GitHubWorkflowFileSignals> result = await collector.CollectAsync(Repository, [".github"]);

        result.IsComplete.Should().BeTrue();
        result.Value.HasTestSignal.Should().BeTrue();
        result.Value.PlatformCount.Should().Be(3);
        mock.Requests.Should().ContainSingle(request => request.Path.Contains("other/shared/contents"));
    }

    [TestMethod]
    public async Task The_signals_include_a_local_workflow_that_the_actions_lockfile_syntax_references()
    {
        // Arrange
        HttpMock mock = CreateMock();
        mock.ForGet($"{WorkflowsUrl}?*").RespondsWithContent("""[{"path":".github/workflows/main.yml"}]""");
        mock.ForGet($"{WorkflowsUrl}/main.yml?*")
            .RespondsWithContent(Workflow("jobs:\n  build:\n    uses: $/.github/workflows/build.yml\n"));

        mock.ForGet($"{WorkflowsUrl}/build.yml?*")
            .RespondsWithContent(Workflow("jobs:\n  build:\n    steps:\n      - run: dotnet test\n"));

        using var client = new GitHubApiClient(NullLogger.Instance, null, null, mock.GetMessageHandler());

        // Act
        Tracked<GitHubWorkflowFileSignals> result =
            await new GitHubWorkflowFileCollector(client).CollectAsync(Repository, [".github"]);

        // Assert
        result.IsComplete.Should().BeTrue();
        result.Value.HasTestSignal.Should().BeTrue();
    }

    [TestMethod]
    public async Task Leaves_workflow_signals_unknown_when_a_reference_is_inaccessible()
    {
        HttpMock mock = CreateMockOfCallingWorkflow();
        mock.ForGet(SharedWorkflowUrl).RespondsWithStatus(HttpStatusCode.NotFound);

        using var client = new GitHubApiClient(NullLogger.Instance, null, null, mock.GetMessageHandler());
        var collector = new GitHubWorkflowFileCollector(client);

        Tracked<GitHubWorkflowFileSignals> result = await collector.CollectAsync(Repository, [".github"]);

        result.IsComplete.Should().BeFalse();
    }

    [TestMethod]
    public async Task Keeps_the_signals_of_the_sampled_workflows_when_a_repository_has_more()
    {
        HttpMock mock = CreateMock();
        mock.ForGet($"{WorkflowsUrl}?*").RespondsWithContent("""
            [{"path":".github/workflows/1.yml"},{"path":".github/workflows/2.yml"},
             {"path":".github/workflows/3.yml"},{"path":".github/workflows/4.yml"},
             {"path":".github/workflows/5.yml"},{"path":".github/workflows/6.yml"}]
            """);
        mock.ForGet($"{WorkflowsUrl}/*?*")
            .RespondsWithContent(Workflow("jobs:\n  build:\n    steps:\n      - run: dotnet test\n"));

        using var client = new GitHubApiClient(NullLogger.Instance, null, null, mock.GetMessageHandler());

        Tracked<GitHubWorkflowFileSignals> result =
            await new GitHubWorkflowFileCollector(client).CollectAsync(Repository, [".github"]);

        result.IsComplete.Should().BeTrue("an unread workflow can only add a signal, which lowers the risk");
        result.Value.HasTestSignal.Should().BeTrue();
        mock.Requests.Should().NotContain(request => request.Path.Contains("6.yml"), "only a sample of five is read");
    }

    [TestMethod]
    public async Task Keeps_the_signals_of_a_repository_with_a_workflow_that_github_cannot_parse()
    {
        // Arrange
        HttpMock mock = CreateMock();
        mock.ForGet($"{WorkflowsUrl}?*").RespondsWithContent("""[{"path":".github/workflows/answer.yml"}]""");
        mock.ForGet($"{WorkflowsUrl}/*?*")
            .RespondsWithContent(Workflow("jobs:\n  answer:\n    steps:\n      - run: |\n          dotnet test\nUnindented text\n"));

        using var client = new GitHubApiClient(NullLogger.Instance, null, null, mock.GetMessageHandler());

        // Act
        Tracked<GitHubWorkflowFileSignals> result =
            await new GitHubWorkflowFileCollector(client).CollectAsync(Repository, [".github"]);

        // Assert
        result.IsComplete.Should().BeTrue("GitHub rejects the workflow too, so it cannot call a reusable workflow");
        result.Value.HasTestSignal.Should().BeTrue();
    }

    [TestMethod]
    public async Task Limits_the_number_of_reusable_workflows_fetched()
    {
        HttpMock mock = CreateMock();
        mock.ForGet($"{WorkflowsUrl}?*").RespondsWithContent("""[{"path":".github/workflows/0.yml"}]""");
        mock.ForGet($"{WorkflowsUrl}/{{index}}.yml?*").RespondsWith(request =>
        {
            int index = int.Parse(request.RouteValue("index")!);
            string workflow = Workflow($"jobs:\n  next:\n    uses: ./.github/workflows/{index + 1}.yml\n");
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(workflow) };
        });

        using var client = new GitHubApiClient(NullLogger.Instance, null, null, mock.GetMessageHandler());

        Tracked<GitHubWorkflowFileSignals> result =
            await new GitHubWorkflowFileCollector(client).CollectAsync(Repository, [".github"]);

        result.IsComplete.Should().BeFalse();
        mock.Requests.Should().HaveCount(23, "the listing, the workflow itself, 20 reusable workflows and the Dependabot configuration");
    }

    /// <summary>
    /// Creates a mock of a repository with a workflow that calls a reusable workflow from another repository.
    /// </summary>
    private static HttpMock CreateMockOfCallingWorkflow()
    {
        HttpMock mock = CreateMock();
        mock.ForGet($"{WorkflowsUrl}?*").RespondsWithContent("""[{"path":".github/workflows/main.yml"}]""");
        mock.ForGet($"{WorkflowsUrl}/main.yml?*")
            .RespondsWithContent(Workflow("jobs:\n  build:\n    uses: other/shared/.github/workflows/build.yml@v1\n"));

        return mock;
    }

    /// <summary>
    /// Creates a mock of a repository without a Dependabot configuration.
    /// </summary>
    private static HttpMock CreateMock()
    {
        var mock = new HttpMock();
        mock.ForGet("https://api.github.com/repos/acme/widget/contents/.github/dependabot.yml?*")
            .RespondsWithStatus(HttpStatusCode.NotFound);
        return mock;
    }

    private static string Workflow(string content) =>
        $$"""{"content":"{{Convert.ToBase64String(Encoding.UTF8.GetBytes(content))}}"}""";
}
