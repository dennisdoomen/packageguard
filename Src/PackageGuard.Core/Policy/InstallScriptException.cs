using PackageGuard.Core.Package;

namespace PackageGuard.Core.Policy;

/// <summary>
/// Allows an exact npm package artifact to run install scripts.
/// </summary>
/// <param name="Package">The exact package name.</param>
/// <param name="Version">The exact package version.</param>
/// <param name="Integrity">The exact package integrity hash, mutually exclusive with <paramref name="Resolved"/>.</param>
/// <param name="Resolved">The exact resolved artifact URL, mutually exclusive with <paramref name="Integrity"/>.</param>
internal sealed record InstallScriptException(
    string Package,
    string Version,
    string? Integrity,
    string? Resolved)
{
    /// <summary>
    /// Determines whether the exception identifies the exact package version and artifact.
    /// </summary>
    internal bool Matches(PackageInfo package) =>
        package.Name.Equals(Package, StringComparison.OrdinalIgnoreCase) &&
        package.Version.Equals(Version, StringComparison.OrdinalIgnoreCase) &&
        !package.HasConflictingArtifacts &&
        (Integrity is not null && string.Equals(package.PackageIntegrity, Integrity, StringComparison.Ordinal) ||
         Resolved is not null && string.Equals(package.ArtifactUrl, Resolved, StringComparison.Ordinal));
}
