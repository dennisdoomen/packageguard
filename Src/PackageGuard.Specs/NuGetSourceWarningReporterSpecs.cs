using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Meziantou.Extensions.Logging.InMemory;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PackageGuard.Core.Npm;
using PackageGuard.Core.Policy;

namespace PackageGuard.Specs;

[TestClass]
public class NuGetSourceWarningReporterSpecs
{
    private const string SourceWarningText = "may supply the same";

    private string directory;
    private string projectPath;

    [TestInitialize]
    public void SetUp()
    {
        directory = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        Directory.CreateDirectory(Path.Combine(directory, "obj"));
        projectPath = Path.Combine(directory, "test.csproj");
        File.WriteAllText(projectPath, """<Project Sdk="Microsoft.NET.Sdk" />""");

        File.WriteAllText(Path.Combine(directory, "obj", "project.assets.json"),
            """{"version":3,"targets":{},"libraries":{},"project":{"frameworks":{}}}""");

        // The clear elements keep the sources and mappings of the user-level and machine-wide NuGet.Config out of the test
        File.WriteAllText(Path.Combine(directory, "NuGet.Config"), """
            <configuration><packageSources><clear />
              <add key="public" value="https://api.nuget.org/v3/index.json" />
              <add key="private" value="https://private.example.test/v3/index.json" />
            </packageSources><packageSourceMapping><clear /></packageSourceMapping></configuration>
            """);
    }

    [TestCleanup]
    public void CleanUp() => Directory.Delete(directory, true);

    [TestMethod]
    public async Task A_source_warning_does_not_fail_the_analysis_by_default()
    {
        // Arrange
        string configPath = WritePolicy(failOnSourceWarnings: false);

        // Act
        (int exitCode, _) = await AnalyzeAsync(configPath);

        // Assert
        exitCode.Should().Be(0);
    }

    [TestMethod]
    public async Task A_source_warning_fails_the_analysis_when_the_project_asks_for_it()
    {
        // Arrange
        string configPath = WritePolicy(failOnSourceWarnings: true);

        // Act
        (int exitCode, _) = await AnalyzeAsync(configPath);

        // Assert
        exitCode.Should().Be(1);
    }

    [TestMethod]
    public async Task Ignoring_violations_also_ignores_a_failing_source_warning()
    {
        // Arrange
        string configPath = WritePolicy(failOnSourceWarnings: true);

        // Act
        (int exitCode, _) = await AnalyzeAsync(configPath, ignoreViolations: true);

        // Assert
        exitCode.Should().Be(0);
    }

    [TestMethod]
    public async Task Treating_denied_packages_as_warnings_does_not_soften_a_failing_source_warning()
    {
        // Arrange
        string configPath = WritePolicy(failOnSourceWarnings: true);

        // Act
        (int exitCode, _) = await AnalyzeAsync(configPath, treatDenyAsWarning: true);

        // Assert
        exitCode.Should().Be(1);
    }

    [TestMethod]
    public async Task Sources_are_not_checked_when_nuget_scanning_is_disabled()
    {
        // Arrange
        string configPath = WritePolicy(failOnSourceWarnings: true);

        // Act
        (int exitCode, string[] sourceWarnings) = await AnalyzeAsync(configPath, scanNuGet: false);

        // Assert
        exitCode.Should().Be(0);
        sourceWarnings.Should().BeEmpty();
    }

    [TestMethod]
    public async Task The_warning_names_the_source_its_configuration_file_and_the_documentation()
    {
        // Arrange
        string configPath = WritePolicy(failOnSourceWarnings: false);

        // Act
        (_, string[] sourceWarnings) = await AnalyzeAsync(configPath);

        // Assert
        sourceWarnings.Should().ContainSingle().Which.Should()
            .Contain("private")
            .And.Contain("NuGet.Config")
            .And.Contain("https://learn.microsoft.com/en-us/nuget/consume-packages/package-source-mapping");
    }

    [TestMethod]
    public void Deduplicates_findings_but_keeps_failure_from_any_affected_project()
    {
        // Arrange
        var provider = new InMemoryLoggerProvider();
        var reporter = new NuGetSourceWarningReporter(provider.CreateLogger(""));
        string second = Path.Combine(directory, "another.csproj");

        // Act
        reporter.CheckProject(projectPath, new ProjectPolicy());
        reporter.CheckProject(second, new ProjectPolicy { FailOnNugetSourceWarnings = true });
        bool shouldFail = reporter.Complete();

        // Assert
        shouldFail.Should().BeTrue();
        reporter.FailingProjects.Should().BeEquivalentTo(second);
        provider.Logs.Count(entry => entry.Message.Contains(SourceWarningText)).Should().Be(1);

        provider.Logs.Select(entry => entry.Message).Should()
            .Contain(message => message.Contains(projectPath) && message.Contains(second));
    }

    private string WritePolicy(bool failOnSourceWarnings)
    {
        string configPath = Path.Combine(directory, "packageguard.config.json");
        string failValue = failOnSourceWarnings ? "true" : "false";

        File.WriteAllText(configPath,
            """{"settings":{"failOnNugetSourceWarnings":""" + failValue + ""","allow":{"licenses":["MIT"]}}}""");

        return configPath;
    }

    private async Task<(int ExitCode, string[] SourceWarnings)> AnalyzeAsync(string configPath,
        bool ignoreViolations = false, bool scanNuGet = true, bool treatDenyAsWarning = false)
    {
        var provider = new InMemoryLoggerProvider();
        var command = new AnalyzeCommand(provider.CreateLogger(""));

        var settings = new AnalyzeCommandSettings
        {
            ProjectPath = projectPath,
            ConfigPath = configPath,
            SkipRestore = true,
            IgnoreViolations = ignoreViolations,
            ScanNuGet = scanNuGet,
            TreatDenyAsWarning = treatDenyAsWarning,
            NpmPackageManager = NpmPackageManager.None
        };

        int exitCode = await command.ExecuteAsync(null!, settings, CancellationToken.None);

        string[] sourceWarnings = provider.Logs
            .Select(entry => entry.Message)
            .Where(message => message.Contains(SourceWarningText))
            .ToArray();

        return (exitCode, sourceWarnings);
    }
}
