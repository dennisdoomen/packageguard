using System.Xml.Linq;
using NuGet.Configuration;
using PackageGuard.Core.Common;

namespace PackageGuard.Core.CSharp;

/// <summary>
/// Provides the effective NuGet sources and source mappings that apply to a project directory.
/// </summary>
internal sealed class NuGetSourceConfiguration
{
    private static readonly (string Host, string Path)[] NuGetOrgEndpoints =
    [
        ("api.nuget.org", "/v3/index.json"),
        ("www.nuget.org", "/api/v2"),
        ("nuget.org", "/api/v2")
    ];

    private readonly ISettings settings;
    private readonly PackageSourceMapping mapping;
    private readonly PackageSourceMappingSourceItem[] mappingItems;

    /// <summary>
    /// Loads the NuGet configuration that applies to <paramref name="projectDirectory"/> without contacting any source.
    /// </summary>
    public NuGetSourceConfiguration(string projectDirectory)
    {
        settings = Settings.LoadDefaultSettings(projectDirectory);
        mapping = PackageSourceMapping.GetPackageSourceMapping(settings);
        mappingItems = settings.GetSection("packageSourceMapping")?.Items
            .OfType<PackageSourceMappingSourceItem>()
            .ToArray() ?? [];

        PackageSource[] sources = new PackageSourceProvider(settings).LoadPackageSources()
            .Where(source => source.IsEnabled)
            .ToArray();

        PublicSources = sources.Where(IsNuGetOrg).ToArray();
        OtherSources = sources.Where(source => !IsNuGetOrg(source)).ToArray();
    }

    /// <summary>
    /// Gets the enabled sources that point to nuget.org.
    /// </summary>
    public IReadOnlyCollection<PackageSource> PublicSources { get; }

    /// <summary>
    /// Gets the enabled sources that do not point to nuget.org.
    /// </summary>
    public IReadOnlyCollection<PackageSource> OtherSources { get; }

    /// <summary>
    /// Gets a value indicating whether any package source mapping is in effect.
    /// </summary>
    public bool IsMappingEnabled => mapping.IsEnabled;

    /// <summary>
    /// Finds the mapping that belongs to <paramref name="source"/>, or <see langword="null"/> if it has none.
    /// </summary>
    public PackageSourceMappingSourceItem? FindMapping(PackageSource source)
    {
        return mappingItems.FirstOrDefault(item => item.Key.EqualsIgnoreCase(source.Name));
    }

    /// <summary>
    /// Finds the configuration file that defines <paramref name="source"/>.
    /// </summary>
    public string FindSourceFile(PackageSource source)
    {
        SourceItem? item = settings.GetSection("packageSources")?.Items.OfType<SourceItem>()
            .FirstOrDefault(candidate => candidate.Key.EqualsIgnoreCase(source.Name));

        return DescribeFile(item?.ConfigPath);
    }

    /// <summary>
    /// Lists the configuration files that contain a package source mapping section.
    /// </summary>
    public string FindMappingFiles()
    {
        return string.Join(", ", settings.GetConfigFilePaths()
            .Where(path => XDocument.Load(path).Root?.Element("packageSourceMapping") is not null));
    }

    /// <summary>
    /// Returns <paramref name="path"/>, or a placeholder if NuGet did not report where a setting came from.
    /// </summary>
    public static string DescribeFile(string? path)
    {
        return string.IsNullOrWhiteSpace(path) ? "unknown configuration file" : path;
    }

    private static bool IsNuGetOrg(PackageSource source)
    {
        if (!Uri.TryCreate(source.Source, UriKind.Absolute, out Uri? uri) || !HasStandardAddress(uri))
        {
            return false;
        }

        string path = uri.AbsolutePath.TrimEnd('/');

        return NuGetOrgEndpoints.Any(endpoint =>
            uri.Host.EqualsIgnoreCase(endpoint.Host) && path.EqualsIgnoreCase(endpoint.Path));
    }

    private static bool HasStandardAddress(Uri uri)
    {
        bool isHttp = uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp;

        return isHttp && uri.IsDefaultPort && string.IsNullOrEmpty(uri.UserInfo);
    }
}
