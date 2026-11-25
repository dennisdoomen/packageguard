using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using PackageGuard.Core.Policy;
using PackageGuard.Core.Scaffolding;
using Pathy;

namespace PackageGuard;

public class ConfigurationLoader(ILogger logger, string? scanRoot = null)
{
    private bool hasWarnedAboutMissingConfiguration;

    /// <summary>
    /// Creates the function that resolves the policy for a project. Without a <paramref name="configPath"/>, the
    /// configuration files are discovered for each project. Otherwise that one file applies to every project.
    /// </summary>
    /// <remarks>
    /// The returned delegate is called once per project per package during analysis, so it caches every policy
    /// it resolves. Without this, a run with hundreds of packages would re-read and re-parse the same
    /// configuration file (or files) from disk, and re-log "Loading the policies from ..." or "Appending the
    /// policies from ...", hundreds of times over.
    /// </remarks>
    public GetPolicyByProject CreatePolicyResolver(string? configPath)
    {
        if (configPath is not null)
        {
            ProjectPolicy policy = GetConfigurationFromConfigPath(configPath);
            return _ => policy;
        }

        var policiesByProject = new Dictionary<string, ProjectPolicy>(StringComparer.OrdinalIgnoreCase);

        return projectPath =>
        {
            if (!policiesByProject.TryGetValue(projectPath, out ProjectPolicy? policy))
            {
                policy = GetEffectiveConfigurationForProject(projectPath);
                policiesByProject[projectPath] = policy;
            }

            return policy;
        };
    }

    /// <summary>
    /// Gets the effective configuration for a specific project by merging solution-level and project-level configurations.
    /// </summary>
    /// <param name="projectPath">Path to the specific project directory or file</param>
    /// <returns>Merged GlobalSettings for the project</returns>
    public ProjectPolicy GetEffectiveConfigurationForProject(string projectPath)
    {
        List<string> configPaths = DiscoverConfigurationFiles(projectPath);

        if (configPaths.Count == 0)
        {
            return CreateDefaultPolicy();
        }

        var merged = new ProjectPolicy
        {
            AllowList = new AllowList(),
            DenyList = new DenyList(),
            WarnList = new WarnList()
        };

        foreach (var configPath in configPaths)
        {
            logger.LogDebug("Appending the policies from {Path}", ChainablePath.From(configPath));

            var configuration = new ConfigurationBuilder()
                .SetBasePath(Directory.GetCurrentDirectory())
                .AddJsonFile(configPath, optional: true)
                .Build();

            var settings = configuration.GetSection("Settings").Get<PolicySettings>();
            if (settings != null)
            {
                MergeInto(merged, ToPolicy(settings, configPath));
            }
        }

        return merged;
    }

    /// <summary>
    /// Creates the policy used when no configuration file exists: only permissive licenses are allowed, and no
    /// other rules apply. Warns about it once per run, since the policy is resolved for every project.
    /// </summary>
    private ProjectPolicy CreateDefaultPolicy()
    {
        if (!hasWarnedAboutMissingConfiguration)
        {
            hasWarnedAboutMissingConfiguration = true;
            logger.LogWarning(
                "No PackageGuard configuration file found, so only permissive licenses are allowed. " +
                "Run 'packageguard init' to create a configuration file");
        }

        return new ProjectPolicy
        {
            AllowList = new AllowList
            {
                Licenses = LicenseClassifier.GetLicenses(LicenseCategory.Permissive).ToList(),
                LicenseResolution = "Run 'packageguard init' to create a configuration file that allows this license, " +
                                    "or use a different package"
            }
        };
    }

    /// <summary>
    /// Merges the packages, licenses, feeds, and prerelease flags from <paramref name="source"/> into
    /// <paramref name="target"/>, preserving which configuration file each rule was first introduced by.
    /// </summary>
    private static void MergeInto(ProjectPolicy target, ProjectPolicy source)
    {
        target.FailOnNugetSourceWarnings = source.FailOnNugetSourceWarnings ?? target.FailOnNugetSourceWarnings;
        MergePackagePolicy(target.AllowList, source.AllowList);
        if (source.AllowList.Severity.HasValue)
        {
            target.AllowList.Severity = source.AllowList.Severity;
        }
        if (source.Severity.HasValue)
        {
            target.Severity = source.Severity;
        }
        target.AllowList.Feeds.AddRange(source.AllowList.Feeds);
        foreach ((string feed, string sourceFile) in source.AllowList.FeedSourceFiles)
        {
            target.AllowList.FeedSourceFiles.TryAdd(feed, sourceFile);
        }

        target.AllowList.Prerelease = source.AllowList.Prerelease;

        MergePackagePolicy(target.DenyList, source.DenyList);
        if (source.DenyList.Severity.HasValue)
        {
            target.DenyList.Severity = source.DenyList.Severity;
        }
        target.DenyList.Prerelease = source.DenyList.Prerelease;
        target.DenyList.MaxOverallRisk = source.DenyList.MaxOverallRisk ?? target.DenyList.MaxOverallRisk;
        target.DenyList.MaxLegalRisk = source.DenyList.MaxLegalRisk ?? target.DenyList.MaxLegalRisk;
        target.DenyList.MaxSecurityRisk = source.DenyList.MaxSecurityRisk ?? target.DenyList.MaxSecurityRisk;
        target.DenyList.MaxOperationalRisk = source.DenyList.MaxOperationalRisk ?? target.DenyList.MaxOperationalRisk;
        target.DenyList.MaxOsvSeverityScore = source.DenyList.MaxOsvSeverityScore ?? target.DenyList.MaxOsvSeverityScore;
        if (source.DenyList.MaxOverallRiskSeverity.HasValue) target.DenyList.MaxOverallRiskSeverity = source.DenyList.MaxOverallRiskSeverity;
        if (source.DenyList.MaxLegalRiskSeverity.HasValue) target.DenyList.MaxLegalRiskSeverity = source.DenyList.MaxLegalRiskSeverity;
        if (source.DenyList.MaxSecurityRiskSeverity.HasValue) target.DenyList.MaxSecurityRiskSeverity = source.DenyList.MaxSecurityRiskSeverity;
        if (source.DenyList.MaxOperationalRiskSeverity.HasValue) target.DenyList.MaxOperationalRiskSeverity = source.DenyList.MaxOperationalRiskSeverity;
        if (source.DenyList.MaxOsvSeverityScoreSeverity.HasValue) target.DenyList.MaxOsvSeverityScoreSeverity = source.DenyList.MaxOsvSeverityScoreSeverity;
        if (source.DenyList.DenyKnownExploitedSeverity.HasValue) target.DenyList.DenyKnownExploitedSeverity = source.DenyList.DenyKnownExploitedSeverity;
        if (source.DenyList.DenyUnsignedSeverity.HasValue) target.DenyList.DenyUnsignedSeverity = source.DenyList.DenyUnsignedSeverity;
        if (source.DenyList.DenyDeprecatedSeverity.HasValue) target.DenyList.DenyDeprecatedSeverity = source.DenyList.DenyDeprecatedSeverity;
        if (source.DenyList.DenyWithoutRepositorySeverity.HasValue) target.DenyList.DenyWithoutRepositorySeverity = source.DenyList.DenyWithoutRepositorySeverity;
        if (source.DenyList.MinPackageAgeDaysSeverity.HasValue) target.DenyList.MinPackageAgeDaysSeverity = source.DenyList.MinPackageAgeDaysSeverity;
        target.DenyList.DenyKnownExploited = source.DenyList.DenyKnownExploited;
        target.DenyList.DenyUnsigned = source.DenyList.DenyUnsigned;
        target.DenyList.DenyDeprecated = source.DenyList.DenyDeprecated;
        target.DenyList.DenyWithoutRepository = source.DenyList.DenyWithoutRepository;
        if (source.DenyList.DenyInstallScripts is { } denyInstallScripts)
        {
            target.DenyList.DenyInstallScripts = denyInstallScripts;
        }
        target.DenyList.InstallScriptAllowList.AddRange(source.DenyList.InstallScriptAllowList);
        foreach ((string ecosystem, int minAgeDays) in source.DenyList.MinPackageAgeDays)
        {
            target.DenyList.MinPackageAgeDays[ecosystem] = minAgeDays;
        }

        MergePackagePolicy(target.WarnList, source.WarnList);
        target.WarnList.Prerelease = source.WarnList.Prerelease;

        target.RiskExceptions.AddRange(source.RiskExceptions);
        target.VulnerabilityExceptions.AddRange(source.VulnerabilityExceptions);

        target.IgnoredFeeds = [..target.IgnoredFeeds, ..source.IgnoredFeeds];
    }

    /// <summary>
    /// Merges the packages and licenses from <paramref name="source"/> into <paramref name="target"/>,
    /// keeping the first configuration file that introduced each license entry.
    /// </summary>
    private static void MergePackagePolicy(PackagePolicy target, PackagePolicy source)
    {
        target.Packages.AddRange(source.Packages);
        target.Licenses.AddRange(source.Licenses);

        foreach ((string license, string sourceFile) in source.LicenseSourceFiles)
        {
            target.LicenseSourceFiles.TryAdd(license, sourceFile);
        }
    }

    /// <summary>
    /// Discovers configuration files for a specific project in hierarchical order.
    /// Returns configuration files from:
    /// 1. Solution level (if found)
    /// 2. The specific project level only (not sibling projects)
    /// </summary>
    /// <param name="projectPath">Path to the specific project directory or file</param>
    private List<string> DiscoverConfigurationFiles(string projectPath)
    {
        var configFiles = new List<string>();
        ChainablePath path = string.IsNullOrEmpty(projectPath) ? ChainablePath.Current : projectPath;

        // If projectPath points to a specific file, get its directory
        if (path.IsFile)
        {
            path = path.Directory;
        }

        // Find solution directory and add its config files
        ChainablePath solutionDirectory = path.FindParentWithFileMatching("*.sln", "*.slnx");

        if (solutionDirectory.IsNull && scanRoot is not null)
        {
            // The project isn't necessarily nested under the solution directory (e.g. a solution in
            // "src/" that includes sibling "build/" or "tests/" projects), so fall back to the root
            // path that was originally scanned instead of missing the solution-level config entirely.
            // An empty scanRoot (the default when no path argument was given) means the current
            // directory, matching how the rest of this method and the project scanner treat it.
            ChainablePath root = string.IsNullOrEmpty(scanRoot) ? ChainablePath.Current : scanRoot;
            solutionDirectory = root.IsFile ? root.Directory : root;
        }

        if (!solutionDirectory.IsNull)
        {
            AddConfigFilesFromDirectory(configFiles, solutionDirectory);
        }

        // Add config files from the specific project directory (if different from solution directory)
        // Note: This only adds configs for the specified project, not sibling projects
        if (solutionDirectory.IsNull || !path.Equals(solutionDirectory))
        {
            AddConfigFilesFromDirectory(configFiles, path);
        }

        return configFiles;
    }

    /// <summary>
    /// Adds configuration files from a specific directory if they exist.
    /// </summary>
    private void AddConfigFilesFromDirectory(List<string> configFiles, ChainablePath directory)
    {
        logger.LogDebug("Looking for configuration files in {Directory}", directory);

        // Check for packageguard.config.json in the directory
        var packageGuardConfig = directory / "packageguard.config.json";
        if (packageGuardConfig.IsFile)
        {
            configFiles.Add(packageGuardConfig);
            logger.LogDebug("Found {Path}", packageGuardConfig);
        }

        // Check for config.json in .packageguard subdirectory
        var dotPackageGuardConfig = directory / ".packageguard" / "config.json";
        if (dotPackageGuardConfig.IsFile)
        {
            configFiles.Add(dotPackageGuardConfig);
            logger.LogDebug("Found {Path}", dotPackageGuardConfig);
        }
    }

    /// <summary>
    /// Configures the analyzer using a single configuration file.
    /// This is the original behavior for backward compatibility.
    /// </summary>
    public ProjectPolicy GetConfigurationFromConfigPath(string configurationPath)
    {
        logger.LogInformation("Loading the policies from {Path}", ChainablePath.From(configurationPath));

        var configuration = new ConfigurationBuilder()
            .SetBasePath(Directory.GetCurrentDirectory())
            .AddJsonFile(configurationPath, optional: true)
            .AddEnvironmentVariables()
            .Build();

        var settings = configuration.GetSection("Settings").Get<PolicySettings>() ?? new PolicySettings();
        return ToPolicy(settings, configurationPath);
    }

    /// <summary>
    /// Converts the given <paramref name="settings"/> into a <see cref="ProjectPolicy"/>, stamping every
    /// rule it defines with <paramref name="sourceFile"/> so later merging and the <c>explain</c> command
    /// can report which configuration file a rule came from.
    /// </summary>
    private static ProjectPolicy ToPolicy(PolicySettings settings, string sourceFile)
    {
        var policy = new ProjectPolicy
        {
            AllowList = new AllowList(),
            DenyList = new DenyList(),
            WarnList = new WarnList(),
            FailOnNugetSourceWarnings = settings.FailOnNugetSourceWarnings,
            Severity = settings.Severity
        };

        foreach (string package in settings.Allow.Packages)
        {
            string[] segments = package.Split("/");
            policy.AllowList.Packages.Add(new PackageSelector(segments[0], segments.ElementAtOrDefault(1) ?? "")
            {
                SourceFile = sourceFile
            });
        }

        policy.AllowList.Licenses.AddRange(settings.Allow.Licenses);
        foreach (string license in settings.Allow.Licenses)
        {
            policy.AllowList.LicenseSourceFiles[license] = sourceFile;
        }

        policy.AllowList.Feeds.AddRange(settings.Allow.Feeds);
        foreach (string feed in settings.Allow.Feeds)
        {
            policy.AllowList.FeedSourceFiles[feed] = sourceFile;
        }

        policy.AllowList.Prerelease = settings.Allow.Prerelease;
        policy.AllowList.Severity = settings.Allow.Severity;

        foreach (string package in settings.Deny.Packages)
        {
            string[] segments = package.Split("/");
            policy.DenyList.Packages.Add(new PackageSelector(segments[0], segments.ElementAtOrDefault(1) ?? "")
            {
                SourceFile = sourceFile
            });
        }

        policy.DenyList.Licenses.AddRange(settings.Deny.Licenses);
        foreach (string license in settings.Deny.Licenses)
        {
            policy.DenyList.LicenseSourceFiles[license] = sourceFile;
        }

        policy.DenyList.Prerelease = settings.Deny.Prerelease;
        policy.DenyList.Severity = settings.Deny.Severity;
        policy.DenyList.MaxOverallRisk = settings.Deny.MaxOverallRisk;
        policy.DenyList.MaxLegalRisk = settings.Deny.MaxLegalRisk;
        policy.DenyList.MaxSecurityRisk = settings.Deny.MaxSecurityRisk;
        policy.DenyList.MaxOperationalRisk = settings.Deny.MaxOperationalRisk;
        policy.DenyList.MaxOsvSeverityScore = settings.Deny.MaxOsvSeverityScore;
        policy.DenyList.DenyKnownExploited = settings.Deny.DenyKnownExploited;
        policy.DenyList.DenyUnsigned = settings.Deny.DenyUnsigned;
        policy.DenyList.DenyDeprecated = settings.Deny.DenyDeprecated;
        policy.DenyList.DenyWithoutRepository = settings.Deny.DenyWithoutRepository;
        policy.DenyList.DenyInstallScripts = settings.Deny.DenyInstallScripts;
        AddInstallScriptAllowList(policy.DenyList, settings.Deny.InstallScriptAllowList);

        foreach ((string ecosystem, int minAgeDays) in settings.Deny.MinPackageAgeDays)
        {
            policy.DenyList.MinPackageAgeDays[ecosystem] = minAgeDays;
        }
        policy.DenyList.MaxOverallRiskSeverity = settings.Deny.MaxOverallRiskSeverity;
        policy.DenyList.MaxLegalRiskSeverity = settings.Deny.MaxLegalRiskSeverity;
        policy.DenyList.MaxSecurityRiskSeverity = settings.Deny.MaxSecurityRiskSeverity;
        policy.DenyList.MaxOperationalRiskSeverity = settings.Deny.MaxOperationalRiskSeverity;
        policy.DenyList.MaxOsvSeverityScoreSeverity = settings.Deny.MaxOsvSeverityScoreSeverity;
        policy.DenyList.DenyKnownExploitedSeverity = settings.Deny.DenyKnownExploitedSeverity;
        policy.DenyList.DenyUnsignedSeverity = settings.Deny.DenyUnsignedSeverity;
        policy.DenyList.DenyDeprecatedSeverity = settings.Deny.DenyDeprecatedSeverity;
        policy.DenyList.DenyWithoutRepositorySeverity = settings.Deny.DenyWithoutRepositorySeverity;
        policy.DenyList.MinPackageAgeDaysSeverity = settings.Deny.MinPackageAgeDaysSeverity;

        foreach (string package in settings.Warn.Packages)
        {
            string[] segments = package.Split("/");
            policy.WarnList.Packages.Add(new PackageSelector(segments[0], segments.ElementAtOrDefault(1) ?? "")
            {
                SourceFile = sourceFile
            });
        }

        policy.WarnList.Licenses.AddRange(settings.Warn.Licenses);
        foreach (string license in settings.Warn.Licenses)
        {
            policy.WarnList.LicenseSourceFiles[license] = sourceFile;
        }

        policy.WarnList.Prerelease = settings.Warn.Prerelease;

        foreach (PolicySettings.RiskExceptionItem exception in settings.RiskExceptions)
        {
            policy.RiskExceptions.Add(new RiskException
            {
                Package = exception.Package,
                Versions = exception.Versions,
                Reason = exception.Reason,
                ExpiresOn = exception.ExpiresOn,
                SourceFile = sourceFile
            });
        }

        foreach (PolicySettings.VulnerabilityExceptionItem exception in settings.VulnerabilityExceptions)
        {
            policy.VulnerabilityExceptions.Add(new VulnerabilityException
            {
                Vulnerability = exception.Vulnerability,
                Package = exception.Package,
                Reason = exception.Reason,
                ReviewOn = exception.ReviewOn
            });
        }

        policy.IgnoredFeeds = settings.IgnoredFeeds;

        return policy;
    }

    private static void AddInstallScriptAllowList(DenyList denyList,
        PolicySettings.InstallScriptAllowListItem[] exceptions)
    {
        foreach (PolicySettings.InstallScriptAllowListItem exception in exceptions)
        {
            ValidateInstallScriptAllowListItem(exception);
            denyList.InstallScriptAllowList.Add(new InstallScriptException(
                exception.Package!,
                exception.Version!,
                exception.Integrity,
                exception.Resolved));
        }
    }

    private static void ValidateInstallScriptAllowListItem(PolicySettings.InstallScriptAllowListItem exception)
    {
        if (string.IsNullOrWhiteSpace(exception.Package))
        {
            throw new InvalidDataException("Every installScriptAllowList entry needs a package");
        }

        if (string.IsNullOrWhiteSpace(exception.Version))
        {
            throw new InvalidDataException("Every installScriptAllowList entry needs an exact version");
        }

        bool hasIntegrity = !string.IsNullOrWhiteSpace(exception.Integrity);
        bool hasResolved = !string.IsNullOrWhiteSpace(exception.Resolved);
        if (hasIntegrity == hasResolved)
        {
            throw new InvalidDataException(
                "Every installScriptAllowList entry needs exactly one of integrity or resolved");
        }
    }
}
