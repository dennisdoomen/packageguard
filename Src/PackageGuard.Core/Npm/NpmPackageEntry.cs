using System.Text.Json.Serialization;
using JetBrains.Annotations;

namespace PackageGuard.Core.Npm;

/// <summary>
/// Represents a single package entry in the npm package-lock.json file.
/// </summary>
[UsedImplicitly(ImplicitUseTargetFlags.WithMembers)]
internal class NpmPackageEntry
{
    /// <summary>
    /// Gets or sets the real name of the package. npm only records it when it differs from the folder name, such as for
    /// an aliased package.
    /// </summary>
    [JsonPropertyName("name")]
    public string? Name { get; set; }

    [JsonPropertyName("version")]
    public string? Version { get; set; }

    [JsonPropertyName("resolved")]
    public string? Resolved { get; set; }

    /// <summary>
    /// Gets or sets the hash of the package tarball, such as <c>sha512-…</c>. npm uses it to check that the downloaded
    /// tarball is the one that was locked, so it identifies the exact artifact.
    /// </summary>
    [JsonPropertyName("integrity")]
    public string? IntegrityHash { get; set; }

    /// <summary>
    /// Gets or sets whether npm recorded that the package runs a script during installation. npm omits the marker when
    /// it found none, so <c>null</c> means that the lockfile does not confirm either way.
    /// </summary>
    [JsonPropertyName("hasInstallScript")]
    public bool? HasInstallScript { get; set; }

    [JsonPropertyName("license")]
    public string? License { get; set; }

    [JsonPropertyName("dependencies")]
    public Dictionary<string, string>? Dependencies { get; set; }
}
