using System;
using System.IO.Compression;
using System.Linq;
using Fallout.Common;
using Fallout.Common.CI.GitHubActions;
using Fallout.Common.IO;
using Fallout.Solutions;
using Fallout.Common.Tooling;
using Fallout.Common.Tools.Coverlet;
using Fallout.Common.Tools.DotNet;
using Fallout.Common.Tools.GitVersion;
using Fallout.Common.Tools.ReportGenerator;
using Fallout.Common.Utilities;
using Fallout.Common.Utilities.Collections;
using static Fallout.Common.Tools.DotNet.DotNetTasks;
using static Fallout.Common.Tools.ReportGenerator.ReportGeneratorTasks;
using static Serilog.Log;

class Build : FalloutBuild
{
    /// <summary>
    /// The name of the environment variable used to override the output directory for PackageGuard risk reports during self-scanning.
    /// </summary>
    const string PackageGuardReportDirectoryEnvironmentVariable = "PACKAGEGUARD_REPORT_DIRECTORY";

    /// Support plugins are available for:
    ///   - JetBrains ReSharper        https://nuke.build/resharper
    ///   - JetBrains Rider            https://nuke.build/rider
    ///   - Microsoft VisualStudio     https://nuke.build/visualstudio
    ///   - Microsoft VSCode           https://nuke.build/vscode
    public static int Main() => Execute<Build>(x => x.Default);

    [Parameter("Configuration to build - Default is 'Debug' (local) or 'Release' (server)")]
    readonly Configuration Configuration = IsLocalBuild ? Configuration.Debug : Configuration.Release;

    GitHubActions GitHubActions => GitHubActions.Instance;

    string BranchSpec => GitHubActions?.Ref;

    string BuildNumber => GitHubActions?.RunNumber.ToString();

    [Parameter("The key to push to Nuget")]
    [Secret]
    readonly string NuGetApiKey;

    [Parameter("The key to use for scanning packages on GitHub")]
    [Secret]
    readonly string GitHubApiKey;

    [Parameter("Collect all PackageGuard risk data again instead of reusing the cached data")]
    readonly bool RefreshRiskCache;

    [Solution(GenerateProjects = true)]
    readonly Solution Solution;

    [GitVersion(Framework = "net10.0", NoFetch = true, NoCache = true)]
    readonly GitVersion GitVersion;

    [NuGetPackage("JetBrains.ReSharper.GlobalTools", "inspectcode.exe")]
    Tool InspectCode;

    string Value;

    AbsolutePath ArtifactsDirectory => RootDirectory / "Artifacts";

    AbsolutePath TestResultsDirectory => RootDirectory / "TestResults";

    string SemVer;

    Target CalculateNugetVersion => _ => _
        .Executes(() =>
        {
            SemVer = GitVersion?.SemVer ?? "0.0.0-dev";
            if (IsPullRequest)
            {
                Information(
                    "Branch spec {branchspec} is a pull request. Adding build number {buildnumber}",
                    BranchSpec, BuildNumber);

                SemVer = string.Join('.', SemVer.Split('.').Take(3).Union(new[]
                {
                    BuildNumber
                }));
            }

            Information("SemVer = {semver}", SemVer);
        });

    Target Compile => _ => _
        .DependsOn(CalculateNugetVersion)
        .Executes(() =>
        {
            ReportSummary(s => s
                .WhenNotNull(SemVer, (summary, semVer) => summary
                    .AddPair("Version", semVer)));

            DotNetBuild(s => s
                .SetProjectFile(Solution)
                .SetConfiguration(Configuration)
                .SetVersion(SemVer)
                .SetAssemblyVersion(GitVersion?.AssemblySemVer ?? SemVer)
                .SetFileVersion(GitVersion?.AssemblySemFileVer ?? SemVer)
                .SetInformationalVersion(GitVersion?.InformationalVersion ?? SemVer));
        });

    Target RunInspectCode => _ => _
        .DependsOn(Compile)
        .Executes(() =>
        {
            InspectCode($"PackageGuard.slnx -o={ArtifactsDirectory / "CodeIssues.sarif"} --no-build --dotnetcoresdk=10.0.401");
        });

    Target RunTests => _ => _
        .DependsOn(Compile, RunInspectCode)
        .Executes(() =>
        {
            TestResultsDirectory.CreateOrCleanDirectory();
            var project = Solution.PackageGuard_Specs;

            DotNetTest(s => s
                // We run tests in debug mode so that Fluent Assertions can show the names of variables
                .SetConfiguration(Configuration.Debug)
                .SetDataCollector("XPlat Code Coverage")
                .EnableCollectCoverage()
                .SetResultsDirectory(TestResultsDirectory)
                .SetProjectFile(project)
                .WhenNotNull(GitHubApiKey, (ss, key) => ss
                    .SetProcessEnvironmentVariable("GITHUB_API_KEY", key)
                )
                .CombineWith(project.GetTargetFrameworks(),
                    (ss, framework) => ss
                        .SetFramework(framework)
                        .AddLoggers($"trx;LogFileName={project!.Name}_{framework}.trx")
                ));
        });

    Target ApiChecks => _ => _
        .DependsOn(Compile)
        .Executes(() =>
        {
            var project = Solution.PackageGuard_ApiVerificationTests;

            DotNetTest(s => s
                .SetConfiguration(Configuration)
                .SetProcessEnvironmentVariable("DOTNET_CLI_UI_LANGUAGE", "en-US")
                .SetResultsDirectory(TestResultsDirectory)
                .SetProjectFile(project)
                .AddLoggers($"trx;LogFileName={project!.Name}.trx"));
        });

    Target RunPackageGuard => _ => _
        .DependsOn(Compile)
        .Executes(() =>
        {
            var project = Solution.PackageGuard;
            AbsolutePath reportDirectory = ArtifactsDirectory / "PackageGuardReports";
            reportDirectory.CreateOrCleanDirectory();

            Configure<DotNetRunSettings> configurator = s => s
                .SetProjectFile(project)
                .SetFramework("net10.0")
                .SetConfiguration(Configuration)
                .WhenNotNull(GitHubApiKey, (ss, key) => ss
                    .AddApplicationArguments($"--github-api-key={key}")
                    .AddProcessRedactedSecrets(key))
                .AddApplicationArguments("--use-caching")
                .AddApplicationArguments($"{RootDirectory}")
                .EnableNoBuild()
                .EnableNoRestore();

            Information("Running PackageGuard with explicit config path and risk reporting:");
            DotNetRun(s => configurator(s)
                .SetProcessEnvironmentVariable(PackageGuardReportDirectoryEnvironmentVariable, reportDirectory)
                .AddApplicationArguments("--report-risk")
                .When(_ => RefreshRiskCache, ss => ss.AddApplicationArguments("--refresh-risk-cache"))
                .AddApplicationArguments($"--configpath={RootDirectory / ".packageguard" / "config.json"}"));

            Information("Running PackageGuard without explicit config path:");
            DotNetRun(configurator);

            AbsolutePath sbomFile = reportDirectory / "packageguard.cyclonedx.json";

            Information("Running PackageGuard with SBOM generation in Cyclone DX format");
            DotNetRun(s => configurator(s)
                .AddApplicationArguments("--sbom=cyclonedx")
                .AddApplicationArguments($"--sbom-output={sbomFile}"));

            Assert.FileExists(sbomFile, $"Expected PackageGuard to generate an SBOM at {sbomFile}");

            sbomFile = reportDirectory / "packageguard.spdx.json";

            Information("Running PackageGuard with SBOM generation in SPDX format");
            DotNetRun(s => configurator(s)
                .AddApplicationArguments("--sbom=spdx")
                .AddApplicationArguments($"--sbom-output={sbomFile}"));

            Assert.FileExists(sbomFile, $"Expected PackageGuard to generate an SBOM at {sbomFile}");

            // Informational only: it runs the command end to end, but without --severity error it never fails the build.
            // Several findings are expected, since a package can be redundant in the restore graph and still be used in code.
            Information("Running PackageGuard to find redundant package references and version conflicts");
            DotNetRun(s => s
                .SetProjectFile(project)
                .SetFramework("net10.0")
                .SetConfiguration(Configuration)
                .AddApplicationArguments("dependencies")
                .AddApplicationArguments($"--path={RootDirectory}")
                .AddApplicationArguments("--skip-restore")
                .EnableNoBuild()
                .EnableNoRestore());
        });

    Target CodeCoverage => _ => _
        .DependsOn(RunTests)
        .Executes(() =>
        {
            ReportGenerator(s => s
                .SetTargetDirectory(TestResultsDirectory / "reports")
                .AddReports(TestResultsDirectory / "**/coverage.cobertura.xml")
                .AddReportTypes(ReportTypes.lcov, ReportTypes.Html)
                .AddFileFilters("-*.g.cs")
                .AddFileFilters("-*.nuget*")
                .AddFileFilters("-*pathy*")
                .SetAssemblyFilters("+PackageGuard*"));

            string link = TestResultsDirectory / "reports" / "index.html";
            Information($"Code coverage report: \x1b]8;;file://{link.Replace('\\', '/')}\x1b\\{link}\x1b]8;;\x1b\\");
        });

    Target PreparePackageReadme => _ => _
        .Executes(() =>
        {
            var content = (RootDirectory / "README.md").ReadAllText();
            var sections = content.Split(["\n## "], StringSplitOptions.RemoveEmptyEntries);

            string[] headersToInclude =
            [
                "Documentation",
                "About",
                "Versioning",
                "Credits"
            ];

            var readmeContent = "## " + string.Join("\n## ", sections
                .Where(section => headersToInclude.Any(header => section.StartsWith(header, StringComparison.OrdinalIgnoreCase))));

            (ArtifactsDirectory / "Readme.md").WriteAllText(readmeContent);
        });

    Target Pack => _ => _
        .DependsOn(CalculateNugetVersion)
        .DependsOn(ApiChecks)
        .DependsOn(CodeCoverage)
        .DependsOn(RunPackageGuard)
        .DependsOn(PreparePackageReadme)
        .Executes(() =>
        {
            ReportSummary(s => s
                .WhenNotNull(SemVer, (c, semVer) => c
                    .AddPair("Packed version", semVer)));

            DotNetPack(s => s
                .SetProject(Solution.PackageGuard)
                .SetOutputDirectory(ArtifactsDirectory)
                .SetConfiguration(Configuration)
                .EnableNoLogo()
                .EnableNoRestore()
                .EnableContinuousIntegrationBuild() // Necessary for deterministic builds
                .SetVersion(SemVer));
        });

    Target PublishBinary => _ => _
        .DependsOn(Pack)
        .OnlyWhenDynamic(() => IsTag)
        .Executes(() =>
        {
            var publishDirectory = ArtifactsDirectory / "publish";
            publishDirectory.CreateOrCleanDirectory();

            // Publish as platform-agnostic framework-dependent deployment
            DotNetPublish(s => s
                .SetProject(Solution.PackageGuard)
                .SetFramework("net10.0")
                .SetConfiguration(Configuration)
                .SetOutput(publishDirectory)
                .SetVersion(SemVer));

            // Create ZIP file
            var zipFileName = $"PackageGuard-{SemVer}.zip";
            var zipFilePath = ArtifactsDirectory / zipFileName;

            Information($"Creating ZIP file: {zipFilePath}");
            ZipFile.CreateFromDirectory(publishDirectory, zipFilePath, CompressionLevel.Optimal, false);

            ReportSummary(s => s
                .AddPair("Binary ZIP", zipFileName));
        });

    Target Push => _ => _
        .DependsOn(Pack)
        .OnlyWhenDynamic(() => IsTag)
        .ProceedAfterFailure()
        .Executes(() =>
        {
            var packages = ArtifactsDirectory.GlobFiles("*.nupkg");

            Assert.NotEmpty(packages);

            DotNetNuGetPush(s => s
                .SetApiKey(NuGetApiKey)
                .EnableSkipDuplicate()
                .SetSource("https://api.nuget.org/v3/index.json")
                .EnableNoSymbols()
                .CombineWith(packages,
                    (v, path) => v.SetTargetPath(path)));
        });

    Target Default => _ => _
        .DependsOn(Pack)
        .DependsOn(Push)
        .DependsOn(PublishBinary);

    bool IsPullRequest => GitHubActions?.IsPullRequest ?? false;

    bool IsTag => BranchSpec != null && BranchSpec.Contains("refs/tags", StringComparison.OrdinalIgnoreCase);
}
