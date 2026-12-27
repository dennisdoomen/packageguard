using PackageGuard.Core.Package;

namespace PackageGuard.Core.Policy;

/// <summary>
/// Represents the configuration policies applicable to a project, including
/// allowed packages, licenses and feeds, and denied packages and licenses.
/// </summary>
public class ProjectPolicy
{
    /// <summary>
    /// Gets or sets whether a NuGet source warning for this project fails the analysis. <see langword="null"/> means
    /// that no configuration file set it, so a parent configuration decides, and the analysis only warns if none does.
    /// </summary>
    internal bool? FailOnNugetSourceWarnings { get; set; }

    /// <summary>
    /// Gets or sets the default severity for policy violations. <see cref="AllowList"/> and
    /// <see cref="DenyList"/> can override this with their own severity.
    /// </summary>
    public PolicySeverity? Severity { get; set; }

    /// <summary>
    /// If specified, a list of packages, versions, and licenses that are allowed. Everything else is forbidden.
    /// </summary>
    /// <remarks>
    /// Can be overridden by <see cref="DenyList"/>
    /// </remarks>
    public AllowList AllowList { get; init; } = new();

    /// <summary>
    /// If specified, a list of packages, versions, and licenses that are forbidden, even if it was listed in <see cref="AllowList"/>.
    /// </summary>
    public DenyList DenyList { get; init; } = new();

    /// <summary>
    /// If specified, a list of packages and licenses that log a warning instead of failing the build.
    /// A match in <see cref="DenyList"/> always takes precedence over a match here.
    /// </summary>
    public WarnList WarnList { get; init; } = new();

    /// <summary>
    /// Explicit exceptions that keep specific packages (optionally pinned to a version range) from being
    /// denied by <see cref="DenyList"/>'s risk-based rules, even if they exceed a threshold.
    /// </summary>
    public List<RiskException> RiskExceptions { get; init; } = new();

    /// <summary>
    /// Documented decisions that specific vulnerabilities do not apply, until a date on which they must be reviewed.
    /// </summary>
    public List<VulnerabilityException> VulnerabilityExceptions { get; } = new();

    /// <summary>
    /// The exact npm packages that may run install scripts, even if <see cref="DenyList"/> denies such packages.
    /// </summary>
    internal List<InstallScriptException> InstallScriptExceptions { get; } = [];

    /// <summary>
    /// One or more NuGet or NPM feeds that should be completely ignored during the analysis.
    /// </summary>
    /// <value>
    /// Each feed is wildcard string that can match the NPM or NuGet feed name or URL.
    /// </value>
    public string[] IgnoredFeeds { get; set; } = [];

    /// <summary>
    /// Validates the current project policy to ensure that at least one policy
    /// (allowlist, denylist, or warnlist) is specified. Throws an exception if no policies
    /// are defined.
    /// </summary>
    public void Validate()
    {
        if (VulnerabilityExceptions.Any(exception => string.IsNullOrWhiteSpace(exception.Vulnerability) ||
                                                     string.IsNullOrWhiteSpace(exception.Reason) ||
                                                     exception.ReviewOn is null))
        {
            throw new ArgumentException("Every vulnerability exception needs a vulnerability, a reason and a reviewOn date");
        }

        if (this is
            {
                AllowList.HasPolicies: false,
                DenyList: { HasPolicies: false, HasRiskPolicies: false },
                WarnList.HasPolicies: false
            })
        {
            throw new ArgumentException("Either a allowlist or a denylist must be specified");
        }
    }

    /// <summary>
    /// Returns the <see cref="RiskExceptions"/> entry that currently applies to <paramref name="package"/>,
    /// exempting it from <see cref="DenyList"/>'s risk-based rules, or <see langword="null"/> when none applies.
    /// </summary>
    internal RiskException? FindApplicableRiskException(PackageInfo package) =>
        RiskExceptions.FirstOrDefault(exception => exception.Matches(package));

    /// <summary>
    /// Returns the <see cref="VulnerabilityExceptions"/> entry that covers <paramref name="vulnerability"/> of
    /// <paramref name="package"/>, or <see langword="null"/> when there is none.
    /// </summary>
    internal VulnerabilityException? FindVulnerabilityException(PackageInfo package, OsvVulnerabilityRecord vulnerability) =>
        VulnerabilityExceptions.FirstOrDefault(exception => exception.Matches(package, vulnerability));

    /// <summary>
    /// Determines whether <paramref name="package"/> is covered by a <see cref="RiskExceptions"/> entry that
    /// currently applies, exempting it from <see cref="DenyList"/>'s risk-based rules.
    /// </summary>
    internal bool IsExcludedFromRiskDenial(PackageInfo package) => FindApplicableRiskException(package) is not null;

    /// <summary>
    /// Resolves the effective severity for a rule: <paramref name="ruleSeverity"/> when the rule itself sets
    /// one, falling back to this policy's own <see cref="Severity"/>, and then to <see cref="PolicySeverity.Error"/>.
    /// </summary>
    internal PolicySeverity ResolveSeverity(PolicySeverity? ruleSeverity) =>
        ruleSeverity ?? Severity ?? PolicySeverity.Error;

    /// <summary>
    /// Updates <see cref="PackageInfo.IsLicensePolicyCompatible"/> by checking the license of <paramref name="package"/>
    /// against the allowed and denied licenses, ANDing the result with any previously recorded compatibility value.
    /// </summary>
    internal void UpdateLicenseCompatibility(PackageInfo package)
    {
        bool allowlistCompatible = AllowList.Licenses.Count == 0 ||
                                   LicenseExpression.FindAllowingEntries(package.License, AllowList.Licenses).Count > 0 ||
                                   AllowList.MatchesPackageEntry(package);

        bool denylistCompatible = LicenseExpression.FindRestrictingEntries(package.License, DenyList.Licenses).Count == 0;

        package.IsLicensePolicyCompatible ??= true;
        package.IsLicensePolicyCompatible &= allowlistCompatible && denylistCompatible;
    }
}
