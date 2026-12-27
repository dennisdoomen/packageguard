using PackageGuard.Core.Common;
using PackageGuard.Core.Policy;
using JetBrains.Annotations;
using Microsoft.Extensions.Configuration;

namespace PackageGuard;

/// <summary>
/// The raw shape of the <c>settings</c> section of a PackageGuard configuration file, as <see cref="ConfigurationLoader"/>
/// binds it from JSON. <see cref="ConfigurationLoader"/> converts an instance of this class into the <see cref="ProjectPolicy"/>
/// the rest of the analysis works with.
/// </summary>
public class PolicySettings
{
    /// <summary>
    /// Gets or sets whether a scan fails when the NuGet configuration allows nuget.org and another source to supply the
    /// same package. When <see langword="null"/>, the setting is inherited from a parent configuration, or the scan only warns.
    /// </summary>
    [UsedImplicitly]
    public bool? FailOnNugetSourceWarnings { get; set; }

    /// <summary>
    /// Gets or sets the default severity for policy violations. <see langword="null"/> means the default
    /// of <see cref="PolicySeverity.Error"/> applies unless <see cref="PolicyItem.Severity"/> or one of the
    /// deny list's risk-gate <c>*Severity</c> properties overrides it for a specific rule.
    /// </summary>
    [UsedImplicitly]
    public PolicySeverity? Severity { get; set; }

    [UsedImplicitly]
    public AllowPolicyItem Allow { get; set; } = new();

    [UsedImplicitly]
    public DenyPolicyItem Deny { get; set; } = new();

    [UsedImplicitly]
    public WarnPolicyItem Warn { get; set; } = new();

    [UsedImplicitly]
    public RiskExceptionItem[] RiskExceptions { get; set; } = [];

    [UsedImplicitly]
    public VulnerabilityExceptionItem[] VulnerabilityExceptions { get; set; } = [];

    /// <summary>
    /// Gets or initializes the exact npm packages that <see cref="DenyPolicyItem.DenyInstallScripts"/> does not deny.
    /// </summary>
    [UsedImplicitly]
    public InstallScriptExceptionItem[] InstallScriptExceptions { get; init; } = [];

    [UsedImplicitly]
    public string[] IgnoredFeeds { get; set; } = [];

    /// <summary>
    /// The settings shared by the <c>allow</c> and <c>deny</c> sections: the packages and licenses the section
    /// matches, and the severity a match resolves to.
    /// </summary>
    public class PolicyItem
    {
        /// <summary>
        /// Gets or sets the severity for a match against this section. <see langword="null"/> falls back to the
        /// policy-wide <see cref="PolicySettings.Severity"/>, and then to <see cref="PolicySeverity.Error"/>.
        /// </summary>
        [UsedImplicitly]
        public PolicySeverity? Severity { get; set; }

        [UsedImplicitly]
        public string[] Packages { get; set; } = [];

        [UsedImplicitly]
        public string[] Licenses { get; set; } = [];
    }

    public class AllowPolicyItem : PolicyItem
    {
        [UsedImplicitly]
        public string[] Feeds { get; set; } = [];

        [UsedImplicitly]
        public bool Prerelease { get; set; } = true;
    }

    public class DenyPolicyItem : PolicyItem
    {
        [UsedImplicitly]
        public bool Prerelease { get; set; }

        [UsedImplicitly]
        public double? MaxOverallRisk { get; set; }

        [UsedImplicitly]
        public double? MaxLegalRisk { get; set; }

        [UsedImplicitly]
        public double? MaxSecurityRisk { get; set; }

        [UsedImplicitly]
        public double? MaxOperationalRisk { get; set; }

        [UsedImplicitly]
        public double? MaxOsvSeverityScore { get; set; }

        [UsedImplicitly]
        public bool DenyKnownExploited { get; set; }

        [UsedImplicitly]
        public bool DenyUnsigned { get; set; }

        [UsedImplicitly]
        public bool DenyDeprecated { get; set; }

        [UsedImplicitly]
        public bool DenyWithoutRepository { get; set; }

        /// <summary>
        /// Gets or initializes whether packages that run npm install lifecycle scripts are denied.
        /// </summary>
        [UsedImplicitly]
        public bool? DenyInstallScripts { get; init; }

        [UsedImplicitly]
        public Dictionary<string, int> MinPackageAgeDays { get; set; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Gets or sets the severity for a <see cref="MaxOverallRisk"/> match. <see langword="null"/> falls back
        /// to <see cref="PolicyItem.Severity"/>, then the policy-wide <see cref="PolicySettings.Severity"/>, then
        /// <see cref="PolicySeverity.Error"/>.
        /// </summary>
        [UsedImplicitly]
        public PolicySeverity? MaxOverallRiskSeverity { get; set; }

        /// <summary>
        /// Gets or sets the severity for a <see cref="MaxLegalRisk"/> match. Falls back the same way as
        /// <see cref="MaxOverallRiskSeverity"/>.
        /// </summary>
        [UsedImplicitly]
        public PolicySeverity? MaxLegalRiskSeverity { get; set; }

        /// <summary>
        /// Gets or sets the severity for a <see cref="MaxSecurityRisk"/> match. Falls back the same way as
        /// <see cref="MaxOverallRiskSeverity"/>.
        /// </summary>
        [UsedImplicitly]
        public PolicySeverity? MaxSecurityRiskSeverity { get; set; }

        /// <summary>
        /// Gets or sets the severity for a <see cref="MaxOperationalRisk"/> match. Falls back the same way as
        /// <see cref="MaxOverallRiskSeverity"/>.
        /// </summary>
        [UsedImplicitly]
        public PolicySeverity? MaxOperationalRiskSeverity { get; set; }

        /// <summary>
        /// Gets or sets the severity for a <see cref="MaxOsvSeverityScore"/> match. Falls back the same way as
        /// <see cref="MaxOverallRiskSeverity"/>.
        /// </summary>
        [UsedImplicitly]
        public PolicySeverity? MaxOsvSeverityScoreSeverity { get; set; }

        /// <summary>
        /// Gets or sets the severity for a <see cref="DenyKnownExploited"/> match. Falls back the same way as
        /// <see cref="MaxOverallRiskSeverity"/>.
        /// </summary>
        [UsedImplicitly]
        public PolicySeverity? DenyKnownExploitedSeverity { get; set; }

        /// <summary>
        /// Gets or sets the severity for a <see cref="DenyUnsigned"/> match. Falls back the same way as
        /// <see cref="MaxOverallRiskSeverity"/>.
        /// </summary>
        [UsedImplicitly]
        public PolicySeverity? DenyUnsignedSeverity { get; set; }

        /// <summary>
        /// Gets or sets the severity for a <see cref="DenyDeprecated"/> match. Falls back the same way as
        /// <see cref="MaxOverallRiskSeverity"/>.
        /// </summary>
        [UsedImplicitly]
        public PolicySeverity? DenyDeprecatedSeverity { get; set; }

        /// <summary>
        /// Gets or sets the severity for a <see cref="DenyWithoutRepository"/> match. Falls back the same way as
        /// <see cref="MaxOverallRiskSeverity"/>.
        /// </summary>
        [UsedImplicitly]
        public PolicySeverity? DenyWithoutRepositorySeverity { get; set; }

        /// <summary>
        /// Gets or sets the severity for a <see cref="MinPackageAgeDays"/> match. Falls back the same way as
        /// <see cref="MaxOverallRiskSeverity"/>.
        /// </summary>
        [UsedImplicitly]
        public PolicySeverity? MinPackageAgeDaysSeverity { get; set; }
    }

    public class WarnPolicyItem
    {
        [UsedImplicitly]
        public string[] Packages { get; set; } = [];

        [UsedImplicitly]
        public string[] Licenses { get; set; } = [];

        [UsedImplicitly]
        public bool Prerelease { get; set; }
    }

    public class VulnerabilityExceptionItem
    {
        [UsedImplicitly]
        public string Vulnerability { get; set; } = "";

        [UsedImplicitly]
        public string Package { get; set; } = "*";

        [UsedImplicitly]
        public string Reason { get; set; } = "";

        [UsedImplicitly]
        public DateOnly? ReviewOn { get; set; }
    }

    public class RiskExceptionItem
    {
        [UsedImplicitly]
        public string Package { get; set; } = "";

        [UsedImplicitly]
        public string? Versions { get; set; }

        [UsedImplicitly]
        public string Reason { get; set; } = "";

        [UsedImplicitly]
        public DateOnly? ExpiresOn { get; set; }
    }

    /// <summary>
    /// Describes an exact npm package artifact that is allowed to run install scripts.
    /// </summary>
    public class InstallScriptExceptionItem
    {
        /// <summary>
        /// Gets or initializes the package name.
        /// </summary>
        [UsedImplicitly]
        public string? Package { get; init; }

        /// <summary>
        /// Gets or initializes the exact package version.
        /// </summary>
        [UsedImplicitly]
        public string? Version { get; init; }

        /// <summary>
        /// Gets or initializes the exact package integrity hash. Mutually exclusive with <see cref="Resolved"/>.
        /// </summary>
        [UsedImplicitly]
        [ConfigurationKeyName("integrity")]
        public string? IntegrityHash { get; init; }

        /// <summary>
        /// Gets or initializes the exact resolved artifact URL. Mutually exclusive with <see cref="IntegrityHash"/>.
        /// </summary>
        [UsedImplicitly]
        public string? Resolved { get; init; }

        /// <summary>
        /// Converts this item to the policy exception it describes.
        /// </summary>
        /// <exception cref="InvalidConfigurationException">
        /// The package or version is missing, or the item does not have exactly one artifact identity.
        /// </exception>
        internal InstallScriptException ToInstallScriptException()
        {
            if (Package.IsNullOrWhiteSpace())
            {
                throw new InvalidConfigurationException("Every installScriptExceptions entry needs a package");
            }

            if (Version.IsNullOrWhiteSpace())
            {
                throw new InvalidConfigurationException("Every installScriptExceptions entry needs an exact version");
            }

            if (IntegrityHash.IsNullOrWhiteSpace() == Resolved.IsNullOrWhiteSpace())
            {
                throw new InvalidConfigurationException(
                    "Every installScriptExceptions entry needs exactly one of integrity or resolved");
            }

            return new InstallScriptException(Package, Version, IntegrityHash, Resolved);
        }
    }
}
