using System.Reflection;
using JetBrains.Annotations;
using Microsoft.Extensions.Logging;
using NuGet.ProjectModel;
using PackageGuard.Core;
using PackageGuard.Core.CSharp;
using PackageGuard.Core.Package;
using PackageGuard.Core.Policy;
using PackageGuard.Core.Risk;
using PackageGuard.Core.Sbom;
using PackageGuard.Reports;
using Spectre.Console;
using Spectre.Console.Cli;

namespace PackageGuard;

/// <summary>
/// CLI command that runs NuGet package analysis against configured allow/deny policies.
/// </summary>
[UsedImplicitly]
public sealed class AnalyzeCommand(ILogger logger) : AsyncCommand<AnalyzeCommandSettings>
{
    /// <summary>
    /// Exit code indicating the analysis completed with no policy violations.
    /// </summary>
    private const int SuccessExitCode = 0;

    /// <summary>
    /// Exit code indicating the analysis found one or more policy violations.
    /// </summary>
    private const int FailureExitCode = 1;

    /// <summary>
    /// Runs the package analysis, reports any policy violations to the console, and writes risk reports when requested.
    /// </summary>
    public override async Task<int> ExecuteAsync(CommandContext context, AnalyzeCommandSettings settings, CancellationToken _)
    {
        // Display PackageGuard version
        var version = Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "Unknown";
        logger.LogHeader($"PackageGuard v{version}");

        if (settings.Verbose)
        {
            logger.LogInformation("Verbose logging enabled — debug-level output is active");
        }

        if (!await IsScanRequiredAsync(settings))
        {
            AnsiConsole.MarkupLine(
                "[green3_1]Skipped the scan, because this pull request does not change any packages or the policy.[/]");

            return SuccessExitCode;
        }

        var analyzer = BuildAnalyzer(logger, settings);
        var sourceWarningReporter = new NuGetSourceWarningReporter(logger);
        analyzer.OnNuGetProjectAnalyzed = sourceWarningReporter.CheckProject;

        // The restore graph is already loaded for the analysis, so keeping it for the dependency hygiene section costs nothing extra
        List<LockFile> lockFiles = [];
        if (settings.ReportRisk)
        {
            analyzer.OnProjectLockFileLoaded = (_, lockFile) => lockFiles.Add(lockFile);
        }

        var loader = new ConfigurationLoader(logger, settings.ProjectPath);

        GetPolicyByProject getPolicy = loader.CreatePolicyResolver(settings.ConfigPath);

        bool sbomRequested = !string.IsNullOrWhiteSpace(settings.Sbom);
        AnalyzerSettings analyzerSettings = settings.ToCoreSettings();
        (PolicyViolation[] violations, PackageInfo[] packages) =
            await RunAnalysisAsync(analyzer, settings, analyzerSettings, getPolicy, sbomRequested);

        logger.LogHeader("Completing analysis");

        if (sbomRequested && packages.Length > 0)
        {
            WriteSbom(settings, packages, logger);
        }

        // Write risk reports before reporting violations so they are always generated when requested
        RiskReportPaths? reportPaths = null;
        if (settings.ReportRisk && packages.Length > 0)
        {
            reportPaths = await WriteRiskReportsAsync(logger, settings, packages, lockFiles, violations);
        }

        int exitCode = ReportViolations(logger, violations, settings);

        if (sourceWarningReporter.Complete() && !settings.IgnoreViolations)
        {
            logger.LogError("NuGet source warnings are configured to fail the analysis for: {Projects}",
                string.Join(", ", sourceWarningReporter.FailingProjects));
            exitCode = FailureExitCode;
        }

        if (reportPaths is not null)
        {
            AnsiConsole.MarkupLine("Detailed risk reports:");
            AnsiConsole.MarkupLine($"HTML: [blue]{Markup.Escape(reportPaths.HtmlPath)}[/]");
            AnsiConsole.MarkupLine($"SARIF: [blue]{Markup.Escape(reportPaths.SarifPath)}[/]");
            AnsiConsole.MarkupLine("");
        }

        return exitCode;
    }

    /// <summary>
    /// Returns <c>false</c> when this is a pull request that cannot change the outcome of the scan.
    /// </summary>
    /// <remarks>
    /// A requested SBOM always needs the scan, since later build steps expect that file. The same goes for a risk report,
    /// unless the user explicitly asked for the faster scan.
    /// </remarks>
    private async Task<bool> IsScanRequiredAsync(AnalyzeCommandSettings settings)
    {
        if (settings.IsPullRequestDetected)
        {
            logger.LogInformation(
                "Detected a pull request, so reusing cached risk data regardless of its age. Use --no-pr for a full scan");
        }

        bool canSkip = settings.PullRequest || settings is { IsPullRequestDetected: true, ReportRisk: false };
        if (!canSkip || !string.IsNullOrWhiteSpace(settings.Sbom))
        {
            return true;
        }

        string path = Path.GetFullPath(string.IsNullOrEmpty(settings.ProjectPath) ? "." : settings.ProjectPath);
        string directory = Directory.Exists(path) ? path : Path.GetDirectoryName(path)!;

        return await new PullRequestChanges(logger, directory).RequireScanAsync(
            settings.PullRequestBase ?? PullRequestChanges.FindBaseFromEnvironment(), settings.ConfigPath);
    }

    private static ProjectAnalyzer BuildAnalyzer(ILogger logger, AnalyzeCommandSettings settings)
    {
        var licenseFetcher = new LicenseFetcher(logger, settings.GitHubApiKey);
        var riskEvaluator = new RiskEvaluator(logger);
        var analyzer = new ProjectAnalyzer(licenseFetcher, riskEvaluator) { Logger = logger };

        if (EnrichmentProgressDisplay.IsSupported(settings.Verbose))
        {
            analyzer.OnRiskEnrichmentProgress = new EnrichmentProgressDisplay().Report;
        }

        return analyzer;
    }

    private static async Task<(PolicyViolation[] violations, PackageInfo[] packages)> RunAnalysisAsync(
        ProjectAnalyzer analyzer,
        AnalyzeCommandSettings settings,
        AnalyzerSettings analyzerSettings,
        GetPolicyByProject getPolicy,
        bool sbomRequested)
    {
        if (settings.ReportRisk || sbomRequested)
        {
            var result = await analyzer.ExecuteAnalysisWithRisk(settings.ProjectPath, analyzerSettings, getPolicy);
            return (result.Violations, result.Packages);
        }

        PolicyViolation[] violations = await analyzer.ExecuteAnalysis(settings.ProjectPath, analyzerSettings, getPolicy);
        return (violations, []);
    }

    private static async Task<RiskReportPaths> WriteRiskReportsAsync(ILogger logger, AnalyzeCommandSettings settings, PackageInfo[] packages,
        IReadOnlyCollection<LockFile> lockFiles,
        IReadOnlyCollection<PolicyViolation> violations)
    {
        logger.LogHeader("Writing risk reports");
        logger.LogInformation("Writing detailed HTML and SARIF risk reports for {PackageCount} packages.", packages.Length);

        IReadOnlyCollection<DependencyFinding> dependencyFindings = new DependencyHygieneAnalyzer().Analyze(lockFiles);

        RiskReportPaths reportPaths = await RiskHtmlReportWriter.WriteAsync(
            settings.ProjectPath, packages, settings.GetReportRiskPath(), dependencyFindings, violations);

        AnsiConsole.MarkupLine("[yellow1]Package Risk Summary:[/]");
        AnsiConsole.MarkupLine("");

        foreach (var package in packages.OrderByDescending(p => p.RiskScore))
        {
            var riskColor = RiskDisplay.GetRiskColor(package.RiskScore);
            AnsiConsole.MarkupLine(
                $"- {Markup.Escape(package.Name)} {Markup.Escape(package.Version)}: [{riskColor}]{RiskDisplay.FormatDecimal(package.RiskScore)}/100 ({RiskDisplay.GetRiskZone(package.RiskScore)})[/]");
        }

        AnsiConsole.MarkupLine("");

        if (dependencyFindings.Count > 0)
        {
            int conflicts = dependencyFindings.Count(f => f.Kind == DependencyFindingKind.VersionConflict);
            AnsiConsole.MarkupLine(
                $"Dependency hygiene: {dependencyFindings.Count - conflicts} redundant references, {conflicts} version conflicts. See the HTML report.");
            AnsiConsole.MarkupLine("");
        }

        return reportPaths;
    }

    private static int ReportViolations(ILogger logger, PolicyViolation[] violations, AnalyzeCommandSettings settings)
    {
        if (violations.Length == 0)
        {
            AnsiConsole.MarkupLine("[green3_1]No policy violations found.[/]");
            return SuccessExitCode;
        }

        // Malicious packages are reported first and apart from the normal violations
        PolicyViolation[] malicious = violations.Where(violation => violation.IsMalicious).ToArray();
        PolicyViolation[] regular = violations.Where(violation => !violation.IsMalicious).ToArray();

        if (malicious.Length > 0)
        {
            AnsiConsole.MarkupLine(
                "[red1]KNOWN MALICIOUS PACKAGES found. Remove them now, and treat every machine that installed them as compromised:[/]");

            AnsiConsole.MarkupLine("");
            WriteViolations(logger, malicious, _ => "MALICIOUS");
        }

        if (regular.Length > 0)
        {
            AnsiConsole.MarkupLine("[red1]Policy violations found:[/]");
            AnsiConsole.MarkupLine("");
            WriteViolations(logger, regular,
                violation => violation.IsWarning || settings.TreatDenyAsWarning ? "WARNING" : "DENIED");
        }

        // A malicious package fails the run even when denies are otherwise treated as warnings
        bool hasFailingViolation = malicious.Length > 0 ||
                                   (regular.Any(violation => !violation.IsWarning) && !settings.TreatDenyAsWarning);

        return hasFailingViolation && !settings.IgnoreViolations ? FailureExitCode : SuccessExitCode;
    }

    private static void WriteViolations(ILogger logger, PolicyViolation[] violations, Func<PolicyViolation, string> getLabel)
    {
        foreach (var violation in violations)
        {
            logger.LogInformation("{Id} {Version} [{Label}]", violation.PackageId, violation.Version, getLabel(violation));
            logger.LogInformation("- License: {License}", FormatLicense(violation));
            logger.LogInformation("- Feed: {Source} ({Url})", violation.FeedName, violation.FeedUrl);

            if (!string.IsNullOrWhiteSpace(violation.Reason))
            {
                logger.LogInformation("- Reason: {Reason}", violation.Reason);
            }

            if (!string.IsNullOrWhiteSpace(violation.Resolution))
            {
                logger.LogInformation("- Resolve: {Resolution}", violation.Resolution);
            }

            if (violation.Projects.Any())
            {
                logger.LogInformation("- Projects:");
            }

            foreach (string project in violation.Projects)
            {
                logger.LogInformation("  - {Project}", project);
            }

            AnsiConsole.MarkupLine("");
        }
    }

    /// <summary>
    /// Returns the license name as a terminal hyperlink to more information about it. Terminals without hyperlink
    /// support get the name followed by the plain URL, and a license without a known URL is returned as is.
    /// </summary>
    private static string FormatLicense(PolicyViolation violation)
    {
        string license = violation.License ?? "Unknown";
        if (RiskReportViewModelBuilder.TryGetLicenseInfoUrl(violation.License, violation.LicenseUrl) is not { } url)
        {
            return license;
        }

        // An OSC 8 escape sequence makes a real terminal hyperlink where supported.
        return AnsiConsole.Profile.Capabilities.Links
            ? $"\u001b]8;;{url}\u001b\\{license}\u001b]8;;\u001b\\"
            : $"{license} ({url})";
    }

    /// <summary>
    /// Writes the SBOM for <paramref name="packages"/> in the requested format
    /// (CycloneDX or SPDX) to <see cref="AnalyzeCommandSettings.SbomOutput"/>.
    /// </summary>
    private static void WriteSbom(AnalyzeCommandSettings settings, PackageInfo[] packages, ILogger logger)
    {
        logger.LogHeader("Writing SBOM");

        SbomWriter.Write(packages, settings.ProjectPath, settings.Sbom!, settings.SbomOutput!);

        AnsiConsole.MarkupLine($"SBOM ({settings.Sbom!.ToLowerInvariant()}): [blue]{Markup.Escape(settings.SbomOutput!)}[/]");
        AnsiConsole.MarkupLine("");
    }

}
