using NuGet.Versioning;
using PackageGuard.Core.Common;
using PackageGuard.Core.Package;

namespace PackageGuard.Core.Policy;

public class DenyList : PackagePolicy
{
    public PolicySeverity? MaxOverallRiskSeverity { get; set; }
    public PolicySeverity? MaxLegalRiskSeverity { get; set; }
    public PolicySeverity? MaxSecurityRiskSeverity { get; set; }
    public PolicySeverity? MaxOperationalRiskSeverity { get; set; }
    public PolicySeverity? MaxOsvSeverityScoreSeverity { get; set; }
    public PolicySeverity? DenyKnownExploitedSeverity { get; set; }
    public PolicySeverity? DenyUnsignedSeverity { get; set; }
    public PolicySeverity? DenyDeprecatedSeverity { get; set; }
    public PolicySeverity? DenyWithoutRepositorySeverity { get; set; }
    public PolicySeverity? MinPackageAgeDaysSeverity { get; set; }
    private const string RiskExceptionResolution =
        "Upgrade or replace the package, or add it to the riskExceptions section of your config. " +
        "Set expiresOn to make the exception temporary";

    private const string VulnerabilityExceptionResolution =
        "Upgrade to a version without these vulnerabilities, or add them to the vulnerabilityExceptions section of your config";

    /// <summary>
    /// Gets or sets whether to deny npm packages that run install lifecycle scripts. A null value means the setting
    /// is not defined in this configuration and should inherit from the parent configuration.
    /// </summary>
    internal bool? DenyInstallScripts { get; set; }

    /// <inheritdoc/>
    internal override bool HasPolicies => base.HasPolicies || DenyInstallScripts is true;

    /// <summary>
    /// Gets or sets a value indicating whether to deny all prerelease packages regardless of package name.
    /// </summary>
    public bool Prerelease { get; set; }

    /// <summary>
    /// Denies a package whose overall risk score (0-100) exceeds this value.
    /// </summary>
    public double? MaxOverallRisk { get; set; }

    /// <summary>
    /// Denies a package whose legal risk score (0-10) exceeds this value.
    /// </summary>
    public double? MaxLegalRisk { get; set; }

    /// <summary>
    /// Denies a package whose security risk score (0-10) exceeds this value.
    /// </summary>
    public double? MaxSecurityRisk { get; set; }

    /// <summary>
    /// Denies a package whose operational risk score (0-10) exceeds this value.
    /// </summary>
    public double? MaxOperationalRisk { get; set; }

    /// <summary>
    /// Denies a package whose highest known OSV vulnerability severity (CVSS score) exceeds this value.
    /// </summary>
    public double? MaxOsvSeverityScore { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether to deny packages that have a vulnerability on the CISA Known
    /// Exploited Vulnerabilities (KEV) list.
    /// </summary>
    public bool DenyKnownExploited { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether to deny packages that are not signed. Packages for which signing
    /// is unknown (not evaluated, e.g. npm packages) are not denied.
    /// </summary>
    public bool DenyUnsigned { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether to deny packages that are marked as deprecated by their registry.
    /// </summary>
    public bool DenyDeprecated { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether to deny packages that don't declare a repository URL.
    /// </summary>
    public bool DenyWithoutRepository { get; set; }

    /// <summary>
    /// Denies a package published more recently than the configured number of days, keyed by package ecosystem
    /// ("nuget" or "npm"). Packages without a known publish date are not denied.
    /// </summary>
    public Dictionary<string, int> MinPackageAgeDays { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Gets a value indicating whether this deny list defines any rule that requires a package's risk signals
    /// (score, signing, deprecation, repository, or publish date) to have been collected beforehand.
    /// </summary>
    internal bool HasRiskPolicies =>
        MaxOverallRisk.HasValue || MaxLegalRisk.HasValue || MaxSecurityRisk.HasValue || MaxOperationalRisk.HasValue ||
        MaxOsvSeverityScore.HasValue || DenyKnownExploited || DenyUnsigned || DenyDeprecated || DenyWithoutRepository || MinPackageAgeDays.Count > 0;

    /// <summary>
    /// Determines if the given package is denied by the licenses or packages defined in this deny list.
    /// </summary>
    internal bool Denies(PackageInfo package) => EvaluateDeny(package).IsMatch;

    /// <summary>
    /// Evaluates the given package against this deny list and explains which rule, if any, denied it.
    /// </summary>
    /// <param name="package">The package to evaluate.</param>
    /// <param name="installScriptExceptions">The npm packages that <see cref="DenyInstallScripts"/> does not deny.</param>
    internal PolicyDecision EvaluateDeny(PackageInfo package, params IEnumerable<InstallScriptException> installScriptExceptions)
    {
        // Check if prerelease packages are denied
        if (Prerelease && NuGetVersion.Parse(package.Version).IsPrerelease)
        {
            return new PolicyDecision
            {
                IsMatch = true,
                Severity = Severity ?? PolicySeverity.Error,
                Reason = "prerelease packages are denied by policy",
                Resolution = "Use a stable version, or set prerelease to false in the deny section of your config"
            };
        }

        IReadOnlyList<string> matchingLicenses = LicenseExpression.FindRestrictingEntries(package.License, Licenses);
        if (matchingLicenses.Count > 0)
        {
            string? licenseSourceFiles = FindLicenseSourceFiles(matchingLicenses);
            return new PolicyDecision
            {
                IsMatch = true,
                Severity = Severity ?? PolicySeverity.Error,
                Reason = LicenseExpression.DescribeMatch("deny list", matchingLicenses, package.License),
                SourceFile = licenseSourceFiles,
                Resolution = $"Use a package with a different license, or remove {LicenseExpression.JoinQuoted(matchingLicenses, "or")} " +
                             $"from the deny section of {DescribeConfigurationFile(licenseSourceFiles)}"
            };
        }

        foreach (PackageSelector selector in Packages)
        {
            if (package.Name.MatchesWildcard(selector.Id) &&
                (selector.VersionRange is null || package.SatisfiesRange(package.Name, selector.VersionRange)))
            {
                return new PolicyDecision
                {
                    IsMatch = true,
                    Severity = Severity ?? PolicySeverity.Error,
                    Reason = $"matches deny list package entry \"{selector.Id}\"",
                    SourceFile = selector.SourceFile,
                    Resolution = $"Use a different package or version, or remove \"{selector.Id}\" from the deny " +
                                 $"section of {DescribeConfigurationFile(selector.SourceFile)}"
                };
            }
        }

        if (DenyInstallScripts is true && package.HasInstallScripts is true &&
            !installScriptExceptions.Any(exception => exception.Matches(package)))
        {
            return new PolicyDecision
            {
                IsMatch = true,
                Severity = Severity ?? PolicySeverity.Error,
                Reason = "runs npm install lifecycle scripts",
                Resolution = "Use a package without install scripts, or add this exact version to the " +
                             "installScriptExceptions section of your config"
            };
        }

        return new PolicyDecision
        {
            IsMatch = false,
            Reason = "no deny list rule matched"
        };
    }

    /// <summary>
    /// Evaluates the given package against the risk-based rules in this deny list (risk score thresholds,
    /// OSV severity cap, signing/deprecation/repository checks, and minimum package age). Requires
    /// <paramref name="package"/> to have already been enriched and scored by the risk pipeline.
    /// </summary>
    /// <remarks>
    /// Every gate is checked, even once one matches: an error-severity gate must still be able to deny the
    /// package when an earlier, warning-severity gate also matches. Among the matching gates, the first one
    /// with error severity wins; only when every matching gate is a warning does the decision stay a warning.
    /// </remarks>
    internal PolicyDecision EvaluateRiskDeny(PackageInfo package)
    {
        List<PolicyDecision> matches = new();

        if (MaxOverallRisk is { } maxOverallRisk && package.RiskScore > maxOverallRisk)
        {
            matches.Add(DenyByRiskRule(
                $"overall risk score {package.RiskScore:0.#} exceeds the maximum of {maxOverallRisk:0.#}",
                MaxOverallRiskSeverity ?? Severity ?? PolicySeverity.Error));
        }

        if (MaxLegalRisk is { } maxLegalRisk && package.RiskDimensions.LegalRisk > maxLegalRisk)
        {
            matches.Add(DenyByRiskRule(
                $"legal risk score {package.RiskDimensions.LegalRisk:0.#} exceeds the maximum of {maxLegalRisk:0.#}",
                MaxLegalRiskSeverity ?? Severity ?? PolicySeverity.Error));
        }

        if (MaxSecurityRisk is { } maxSecurityRisk && package.RiskDimensions.SecurityRisk > maxSecurityRisk)
        {
            matches.Add(DenyByRiskRule(
                $"security risk score {package.RiskDimensions.SecurityRisk:0.#} exceeds the maximum of {maxSecurityRisk:0.#}",
                MaxSecurityRiskSeverity ?? Severity ?? PolicySeverity.Error));
        }

        if (MaxOperationalRisk is { } maxOperationalRisk && package.RiskDimensions.OperationalRisk > maxOperationalRisk)
        {
            matches.Add(DenyByRiskRule(
                $"operational risk score {package.RiskDimensions.OperationalRisk:0.#} exceeds the maximum of {maxOperationalRisk:0.#}",
                MaxOperationalRiskSeverity ?? Severity ?? PolicySeverity.Error));
        }

        if (MaxOsvSeverityScore is { } maxOsvSeverityScore && package.MaxVulnerabilitySeverity > maxOsvSeverityScore)
        {
            matches.Add(DenyByVulnerabilityRule(
                $"highest known OSV severity {package.MaxVulnerabilitySeverity:0.#} exceeds the maximum of {maxOsvSeverityScore:0.#}",
                MaxOsvSeverityScoreSeverity ?? Severity ?? PolicySeverity.Error));
        }

        if (DenyKnownExploited && package.KnownExploitedCveIds is { Length: > 0 } exploitedCveIds)
        {
            matches.Add(DenyByVulnerabilityRule(
                $"has vulnerabilities on the CISA Known Exploited Vulnerabilities list ({string.Join(", ", exploitedCveIds)})",
                DenyKnownExploitedSeverity ?? Severity ?? PolicySeverity.Error));
        }

        if (DenyUnsigned && package.IsPackageSigned == false)
        {
            matches.Add(DenyByRiskRule("package is not signed", DenyUnsignedSeverity ?? Severity ?? PolicySeverity.Error));
        }

        if (DenyDeprecated && package.IsDeprecated == true)
        {
            matches.Add(DenyByRiskRule("package is deprecated", DenyDeprecatedSeverity ?? Severity ?? PolicySeverity.Error));
        }

        if (DenyWithoutRepository && string.IsNullOrWhiteSpace(package.RepositoryUrl))
        {
            matches.Add(DenyByRiskRule("package does not declare a repository URL",
                DenyWithoutRepositorySeverity ?? Severity ?? PolicySeverity.Error));
        }

        if (MinPackageAgeDays.TryGetValue(package.GetPackageEcosystem(), out int minAgeDays) && package.PublishedAt is { } publishedAt)
        {
            TimeSpan age = DateTimeOffset.UtcNow - publishedAt;
            if (age.TotalDays < minAgeDays)
            {
                matches.Add(new PolicyDecision
                {
                    IsMatch = true,
                    Severity = MinPackageAgeDaysSeverity ?? Severity ?? PolicySeverity.Error,
                    Reason = $"published {age.Days} day(s) and {age.Hours} hour(s) ago, " +
                             $"which is less than the minimum age of {minAgeDays} day(s)",
                    Resolution = $"Use an older version, wait until this version is {minAgeDays} day(s) old, or add it to the " +
                                 "riskExceptions section of your config. Set expiresOn to make the exception temporary"
                });
            }
        }

        if (matches.Count == 0)
        {
            return new PolicyDecision
            {
                IsMatch = false,
                Reason = "no risk-based deny list rule matched"
            };
        }

        return matches.FirstOrDefault(match => match.Severity == PolicySeverity.Error) ?? matches[0];
    }

    /// <summary>
    /// Denies a package by a risk-based rule, which upgrading, replacing or a <see cref="RiskException"/> resolves.
    /// </summary>
    private static PolicyDecision DenyByRiskRule(string reason)
    {
        return new PolicyDecision
        {
            IsMatch = true,
            Reason = reason,
            Resolution = RiskExceptionResolution
        };
    }

    private static PolicyDecision DenyByRiskRule(string reason, PolicySeverity severity)
    {
        return new PolicyDecision
        {
            IsMatch = true,
            Severity = severity,
            Reason = reason,
            Resolution = RiskExceptionResolution
        };
    }

    /// <summary>
    /// Denies a package by a rule about known vulnerabilities, which upgrading or a <see cref="VulnerabilityException"/>
    /// resolves.
    /// </summary>
    private static PolicyDecision DenyByVulnerabilityRule(string reason)
    {
        return new PolicyDecision
        {
            IsMatch = true,
            Reason = reason,
            Resolution = VulnerabilityExceptionResolution
        };
    }

    private static PolicyDecision DenyByVulnerabilityRule(string reason, PolicySeverity severity)
    {
        return new PolicyDecision
        {
            IsMatch = true,
            Severity = severity,
            Reason = reason,
            Resolution = VulnerabilityExceptionResolution
        };
    }
}
