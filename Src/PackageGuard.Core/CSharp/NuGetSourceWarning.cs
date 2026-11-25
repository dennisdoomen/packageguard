namespace PackageGuard.Core.CSharp;

/// <summary>
/// Describes two sources that may supply the same package and the configuration that made them available.
/// </summary>
internal sealed record NuGetSourceWarning
{
    /// <summary>
    /// Gets the name of the nuget.org source.
    /// </summary>
    public required string PublicSource { get; init; }

    /// <summary>
    /// Gets the name of the other source that may supply the same packages.
    /// </summary>
    public required string OtherSource { get; init; }

    /// <summary>
    /// Gets the configuration file that defines the nuget.org source.
    /// </summary>
    public required string PublicSourceFile { get; init; }

    /// <summary>
    /// Gets the configuration file that defines the other source.
    /// </summary>
    public required string OtherSourceFile { get; init; }

    /// <summary>
    /// Gets the package ID pattern that both sources map, or an empty string if no source mapping is enabled at all.
    /// </summary>
    public required string Pattern { get; init; }

    /// <summary>
    /// Gets the configuration files that contain the relevant source mappings.
    /// </summary>
    public required string MappingFiles { get; init; }
}
