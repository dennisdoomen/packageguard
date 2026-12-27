using PackageGuard.Core.Common;
using PackageGuard.Core.Package;

namespace PackageGuard.Core.Policy;

/// <summary>
/// Allows an exact npm package artifact to run install scripts.
/// </summary>
/// <param name="Package">The exact package name.</param>
/// <param name="Version">The exact package version.</param>
/// <param name="IntegrityHash">The exact package integrity hash, mutually exclusive with <paramref name="Resolved"/>.</param>
/// <param name="Resolved">The exact resolved artifact URL, mutually exclusive with <paramref name="IntegrityHash"/>.</param>
internal sealed record InstallScriptException(
    string Package,
    string Version,
    string? IntegrityHash,
    string? Resolved)
{
    /// <summary>
    /// Determines whether the exception identifies the exact package version and artifact.
    /// </summary>
    internal bool Matches(PackageInfo package) =>
        package.Name.EqualsIgnoreCase(Package) &&
        package.Version.EqualsIgnoreCase(Version) &&
        MatchesArtifact(package);

    /// <summary>
    /// Determines whether the package comes from the exact file that this exception allows.
    /// </summary>
    private bool MatchesArtifact(PackageInfo package)
    {
        if (package.HasConflictingArtifacts)
        {
            return false;
        }

        bool hasSameHash = IntegrityHash is not null && package.IntegrityHash == IntegrityHash;
        bool hasSameUrl = Resolved is not null && package.ArtifactUrl == Resolved;

        return hasSameHash || hasSameUrl;
    }
}
