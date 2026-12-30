using System;
using System.IO;
using System.Threading.Tasks;
using CliWrap;
using CliWrap.Buffered;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Pathy;

namespace PackageGuard.Specs;

[TestClass]
public class PullRequestChangesSpecs
{
    private readonly ChainablePath repository = ChainablePath.Temp / $"packageguard-{Guid.NewGuid():N}";

    [TestInitialize]
    public async Task CreateRepositoryWithAFeatureBranch()
    {
        repository.CreateDirectoryRecursively();
        await Git("init", "--initial-branch=main");
        Write("App.csproj");
        await Commit();
        await Git("checkout", "-b", "feature");
    }

    [TestMethod]
    [DataRow("readme.md")]
    [DataRow("src/Program.cs")]
    [DataRow("src/config.json")]
    [DataRow(".packageguard/cache.bin")]
    public async Task A_change_that_affects_neither_packages_nor_policy_needs_no_scan(string file)
    {
        // Arrange
        Write(file);
        await Commit();

        // Act
        bool isScanRequired = await new PullRequestChanges(NullLogger.Instance, repository).RequireScanAsync("main", null);

        // Assert
        isScanRequired.Should().BeFalse();
    }

    [TestMethod]
    [DataRow("src/Other.csproj")]
    [DataRow("Directory.Packages.props")]
    [DataRow("NuGet.Config")]
    [DataRow("web/package-lock.json")]
    [DataRow("web/pnpm-lock.yaml")]
    [DataRow(".packageguard/config.json")]
    [DataRow("src/packageguard.config.json")]
    [DataRow("build/policy.json")]
    public async Task A_change_that_affects_packages_or_policy_needs_a_scan(string file)
    {
        // Arrange
        Write(file);
        await Commit();

        // Act
        bool isScanRequired = await new PullRequestChanges(NullLogger.Instance, repository)
            .RequireScanAsync("main", "build/policy.json");

        // Assert
        isScanRequired.Should().BeTrue();
    }

    [TestMethod]
    public async Task A_change_that_is_not_committed_yet_counts_too()
    {
        // Arrange
        Write("package.json");

        // Act
        bool isScanRequired = await new PullRequestChanges(NullLogger.Instance, repository).RequireScanAsync("main", null);

        // Assert
        isScanRequired.Should().BeTrue();
    }

    [TestMethod]
    public async Task A_removed_project_needs_a_scan()
    {
        // Arrange
        await Git("mv", "App.csproj", "App.txt");
        await Commit();

        // Act
        bool isScanRequired = await new PullRequestChanges(NullLogger.Instance, repository).RequireScanAsync("main", null);

        // Assert
        isScanRequired.Should().BeTrue();
    }

    [TestMethod]
    public async Task A_change_outside_the_scanned_folder_counts_too()
    {
        // Arrange
        Write("src/Program.cs");
        Write("Directory.Packages.props");
        await Commit();

        // Act
        bool isScanRequired = await new PullRequestChanges(NullLogger.Instance, repository / "src")
            .RequireScanAsync("main", null);

        // Assert
        isScanRequired.Should().BeTrue();
    }

    [TestMethod]
    public async Task What_changed_on_the_target_branch_in_the_meantime_does_not_count()
    {
        // Arrange
        Write("readme.md");
        await Commit();
        await Git("checkout", "main");
        Write("Directory.Packages.props");
        await Commit();
        await Git("checkout", "feature");

        // Act
        bool isScanRequired = await new PullRequestChanges(NullLogger.Instance, repository).RequireScanAsync("main", null);

        // Assert
        isScanRequired.Should().BeFalse();
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow("origin/not-checked-out")]
    public async Task An_unknown_target_branch_needs_a_scan(string baseReference)
    {
        // Act
        bool isScanRequired = await new PullRequestChanges(NullLogger.Instance, repository)
            .RequireScanAsync(baseReference, null);

        // Assert
        isScanRequired.Should().BeTrue();
    }

    [TestMethod]
    [DoNotParallelize]
    [DataRow("GITHUB_BASE_REF", "release/1.0")]
    [DataRow("SYSTEM_PULLREQUEST_TARGETBRANCH", "refs/heads/release/1.0")]
    public void The_target_branch_is_taken_from_the_ci_system(string variable, string value)
    {
        // Arrange
        string gitHubBase = Environment.GetEnvironmentVariable("GITHUB_BASE_REF");
        Environment.SetEnvironmentVariable("GITHUB_BASE_REF", null);
        string originalValue = Environment.GetEnvironmentVariable(variable);
        Environment.SetEnvironmentVariable(variable, value);

        try
        {
            // Act
            string baseReference = PullRequestChanges.FindBaseFromEnvironment();

            // Assert
            baseReference.Should().Be("origin/release/1.0");
        }
        finally
        {
            Environment.SetEnvironmentVariable(variable, originalValue);
            Environment.SetEnvironmentVariable("GITHUB_BASE_REF", gitHubBase);
        }
    }

    private void Write(string file)
    {
        string path = Path.Combine(repository, file);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "content");
    }

    private async Task Commit()
    {
        await Git("add", "--all", "--force");
        await Git("-c", "user.name=Someone", "-c", "user.email=someone@example.com",
            "commit", "--message", "Some change");
    }

    private async Task Git(params string[] arguments) =>
        await Cli.Wrap("git")
            .WithWorkingDirectory(repository)
            // Hooks and settings of the machine that runs the specs must not affect the outcome
            .WithEnvironmentVariables(variables => variables
                .Set("GIT_CONFIG_GLOBAL", "/dev/null")
                .Set("GIT_CONFIG_NOSYSTEM", "1"))
            .WithArguments(arguments)
            .ExecuteBufferedAsync();
}
