using System.ComponentModel;
using JetBrains.Annotations;
using PackageGuard.Core;
using PackageGuard.Core.Npm;
using Pathy;
using Spectre.Console;
using Spectre.Console.Cli;

namespace PackageGuard;

/// <summary>
/// Defines the command-line settings for the <c>analyze</c> command, controlling project paths, restore behavior,
/// caching, npm scanning, and risk reporting output.
/// </summary>
[UsedImplicitly(ImplicitUseTargetFlags.WithMembers)]
public class AnalyzeCommandSettings : CommandSettings
{
    [Description(
        "The path to a directory containing a .sln/.slnx file and/or a package.json, a specific .sln/.slnx file, a specific .csproj file, or a specific package.json. Defaults to the current working directory")]
    [CommandArgument(0, "[path]")]
    public string ProjectPath { get; set; } = string.Empty;

    [Description(
        "The path to the configuration file. Defaults to hierarchical discovery of packageguard.config.json or .packageguard/config.json files starting from the solution directory.")]
    [CommandOption("-c|--config-path|--configPath")]
    public string? ConfigPath { get; set; }

    [Description("Allow enabling or disabling an interactive mode of \"dotnet restore\". Defaults to true")]
    [CommandOption("-i|--restore-interactive|--restoreinteractive")]
    [DefaultValue(true)]
    public bool Interactive { get; set; } = true;

    [Description("Don't fail the analysis if any violations are found. Defaults to false.")]
    [CommandOption("--ignore-violations|--ignoreviolations|--ignore")]
    [DefaultValue(false)]
    public bool IgnoreViolations { get; set; }

    [Description(
        "Downgrade deny-list violations to warnings instead of failing the build. Defaults to true if the PACKAGEGUARD_DENY_AS_WARNING environment variable is set to anything other than \"false\", or false if it is unset.")]
    [CommandOption("--treat-deny-as-warning|--treatdenyaswarning")]
    public bool TreatDenyAsWarning
    {
        // Spectre.Console.Cli assigns false to a bool flag that is absent from the command line, which would
        // overwrite a property initializer. So read the environment variable here, after binding.
        get => field || IsEnvironmentVariablePresentAndNotFalse("PACKAGEGUARD_DENY_AS_WARNING");
        set;
    }

    [Description("Force restoring the NuGet dependencies, even if the lockfile is up-to-date")]
    [CommandOption("-f|--force-restore|--forcerestore")]
    [DefaultValue(false)]
    public bool ForceRestore { get; set; }

    [Description("Prevent the restore operation from running, even if the lock file is missing or out-of-date")]
    [CommandOption("-s|--skip-restore|--skiprestore")]
    [DefaultValue(false)]
    public bool SkipRestore { get; set; }

    [Description(
        "GitHub API key to use for fetching package licenses. If not specified, you may run into GitHub's rate limiting issues.")]
    [CommandOption("-a|--github-api-key|--githubapikey")]
    public string? GitHubApiKey { get; set; } = Environment.GetEnvironmentVariable("GITHUB_API_KEY");

    [Description("Maintains a cache of the package information to speed up future analysis.")]
    [CommandOption("--use-caching|--usecaching")]
    [DefaultValue(false)]
    public bool UseCaching { get; set; }

    [Description(
        "Overrides the file path where analysis data is cached. Defaults to the \"<workingdirectory>/.packageguard/cache.bin\"")]
    [CommandOption("--cache-file-path|--cachefilepath")]
    public string CacheFilePath { get; set; } = ChainablePath.Current / ".packageguard" / "cache.bin";

    [Description("Force --report-risk to rebuild risk-related package data instead of reusing cached risk entries.")]
    [CommandOption("--refresh-risk-cache|--refreshriskcache")]
    [DefaultValue(false)]
    public bool RefreshRiskCache { get; set; }

    [Description("Maximum age in hours for cached risk-related package data before --report-risk refreshes it. Defaults to 24, or to no limit for a pull request.")]
    [CommandOption("--risk-cache-max-age-hours|--riskcachemaxagehours")]
    public int? RiskCacheMaxAgeHours { get; set; }

    [Description(
        "Speeds up a pull request build. Skips the scan if no file changed that affects the packages or the policy. Otherwise, reuses cached risk data regardless of its age, so only packages that are not in the cache are looked up, and still checks the policy for every package. Implies --use-caching. Pull requests in GitHub Actions and Azure Pipelines are detected automatically. Run a full scan on the main branch regularly to keep the cached data up to date.")]
    [CommandOption("--pr|--pull-request")]
    [DefaultValue(false)]
    public bool PullRequest { get; set; }

    [Description("Always run a full scan, even if PackageGuard detects that it runs for a pull request.")]
    [CommandOption("--no-pr|--no-pull-request")]
    [DefaultValue(false)]
    public bool NoPullRequest { get; set; }

    /// <summary>
    /// Gets a value indicating whether the CI system reports a pull request, while no option asks for or rules out the
    /// faster scan.
    /// </summary>
    internal bool IsPullRequestDetected =>
        !PullRequest && !NoPullRequest && !RefreshRiskCache && PullRequestChanges.FindBaseFromEnvironment() is not null;

    [Description(
        "The branch or commit that --pr compares with to find out what changed, for example origin/main. Defaults to the target branch that GitHub Actions or Azure Pipelines reports.")]
    [CommandOption("--pr-base|--pull-request-base")]
    public string? PullRequestBase { get; set; }

    [Description("Explicitly enable or disable scanning for .csproj, .sln or .slnx files")]
    [CommandOption("--nuget")]
    [DefaultValue(true)]
    public bool ScanNuGet { get; set; }

    [Description(
        "Explicitly specify the package manager to use (npm, yarn, pnpm), or None to disable NPM scanning entirely. If not specified, it will detect it automatically.")]
    [CommandOption("--npm")]
    public NpmPackageManager? NpmPackageManager { get; set; }

    [Description(
        "The directory, package.json or lock file of the npm, yarn or pnpm project, in case it is not in the same directory as the solution or project file.")]
    [CommandOption("--npm-path|--npmpath")]
    public string? NpmProjectPath { get; set; }

    [Description(
        "The path to the npm, yarn or pnpm executable. If not specified, the system PATH is used.")]
    [CommandOption("--npm-exe-path|--npmexepath")]
    public string? NpmExePath { get; set; }

    [Description(
        "Show a colored risk summary in the console and generate detailed HTML/SARIF risk reports. Optionally provide a directory or file path. Directories receive generated file names; explicit filenames are used directly and may overwrite prior files.")]
    [CommandOption("--report-risk|--reportrisk [PATH]")]
    public FlagValue<string> ReportRiskOption { get; set; } = new();

    /// <summary>
    /// Gets a value indicating whether risk reporting was requested via <see cref="ReportRiskOption"/>.
    /// </summary>
    public bool ReportRisk => ReportRiskOption.IsSet;

    [Description("Enable verbose (debug-level) logging output. Combine with --report-risk to see individual HTTP calls to GitHub, OSV, and npm registries.")]
    [CommandOption("-v|--verbose")]
    [DefaultValue(false)]
    public bool Verbose { get; set; }

    [Description(
        "Generate a Software Bill of Materials for the resolved dependency graph, in the given format: cyclonedx or spdx. Requires --sbom-output.")]
    [CommandOption("--sbom")]
    public string? Sbom { get; set; }

    [Description("The output file path for the generated SBOM. Required when --sbom is specified.")]
    [CommandOption("--sbom-output|--sbomoutput")]
    public string? SbomOutput { get; set; }

    /// <summary>
    /// Validates that an explicit <see cref="ConfigPath"/> exists, that <see cref="PullRequest"/> is not combined with an
    /// option that contradicts it, and that <see cref="Sbom"/>, when specified, is a supported format and is paired
    /// with <see cref="SbomOutput"/>.
    /// </summary>
    public override ValidationResult Validate()
    {
        ValidationResult configPathResult = ValidateConfigPath(ConfigPath);
        if (!configPathResult.Successful)
        {
            return configPathResult;
        }

        if (PullRequest && NoPullRequest)
        {
            return ValidationResult.Error("--pr cannot be combined with --no-pr.");
        }

        if (PullRequest && RefreshRiskCache)
        {
            return ValidationResult.Error("--pr reuses cached risk data, so it cannot be combined with --refresh-risk-cache.");
        }

        if (string.IsNullOrWhiteSpace(Sbom))
        {
            return ValidationResult.Success();
        }

        if (!Sbom.Equals("cyclonedx", StringComparison.OrdinalIgnoreCase) &&
            !Sbom.Equals("spdx", StringComparison.OrdinalIgnoreCase))
        {
            return ValidationResult.Error($"--sbom must be either \"cyclonedx\" or \"spdx\", but was \"{Sbom}\".");
        }

        if (string.IsNullOrWhiteSpace(SbomOutput))
        {
            return ValidationResult.Error("--sbom-output must be specified when --sbom is used.");
        }

        return ValidationResult.Success();
    }

    /// <summary>
    /// Returns an error when an explicit <paramref name="configPath"/> does not exist, so a typo in
    /// <c>--config-path</c> stops the run instead of silently loading an empty policy.
    /// </summary>
    internal static ValidationResult ValidateConfigPath(string? configPath)
    {
        if (configPath is not null && !File.Exists(configPath))
        {
            return ValidationResult.Error(
                $"The configuration file {configPath} does not exist. " +
                "Fix the --config-path option, or leave it out to discover the configuration files");
        }

        return ValidationResult.Success();
    }

    /// <summary>
    /// Returns <c>true</c> when the environment variable <paramref name="name"/> is set to anything other than
    /// "false" (case-insensitive), and <c>false</c> when it is unset or explicitly set to "false".
    /// </summary>
    private static bool IsEnvironmentVariablePresentAndNotFalse(string name)
    {
        string? value = Environment.GetEnvironmentVariable(name);

        return value is not null && !value.Equals("false", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Returns the directory or file path that was explicitly provided after <c>--report-risk</c>, or
    /// <c>null</c> when the flag was used without a path (or not used at all).
    /// </summary>
    public string? GetReportRiskPath()
    {
        string reportRiskPath = ReportRiskOption.Value;
        if (string.IsNullOrWhiteSpace(reportRiskPath))
        {
            return null;
        }

        return reportRiskPath;
    }

    /// <summary>
    /// Converts the CLI settings into an <see cref="AnalyzerSettings"/> instance used by the core analysis pipeline.
    /// </summary>
    public AnalyzerSettings ToCoreSettings()
    {
        return new AnalyzerSettings
        {
            ForceRestore = ForceRestore,
            SkipRestore = SkipRestore,
            InteractiveRestore = Interactive,
            CacheFilePath = CacheFilePath,
            NpmPackageManager = NpmPackageManager,
            UseCaching = UseCaching || PullRequest,
            NpmExePath = NpmExePath,
            NpmProjectPath = NpmProjectPath,
            ScanNuGet = ScanNuGet,
            ReportRisk = ReportRisk,
            GitHubApiKey = GitHubApiKey,
            RefreshRiskCache = RefreshRiskCache,
            RiskCacheMaxAge = GetRiskCacheMaxAge()
        };
    }

    /// <summary>
    /// Returns the explicitly specified maximum age, or else no limit for a pull request and 24 hours for other scans.
    /// </summary>
    private TimeSpan GetRiskCacheMaxAge()
    {
        if (RiskCacheMaxAgeHours is null && (PullRequest || IsPullRequestDetected))
        {
            return TimeSpan.MaxValue;
        }

        return TimeSpan.FromHours(Math.Max(0, RiskCacheMaxAgeHours ?? 24));
    }
}
