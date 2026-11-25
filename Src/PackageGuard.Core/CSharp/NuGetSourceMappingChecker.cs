using NuGet.Configuration;
using NuGet.Packaging;
using PackageGuard.Core.Common;

namespace PackageGuard.Core.CSharp;

/// <summary>
/// Detects effective NuGet source mappings that allow nuget.org and another source to supply the same package.
/// </summary>
internal sealed class NuGetSourceMappingChecker
{
    /// <summary>
    /// Checks the NuGet settings that apply to a project directory without contacting any package source.
    /// </summary>
    public IReadOnlyCollection<NuGetSourceWarning> Check(string projectDirectory)
    {
        var configuration = new NuGetSourceConfiguration(projectDirectory);
        var warnings = new List<NuGetSourceWarning>();

        foreach (PackageSource publicSource in configuration.PublicSources)
        {
            foreach (PackageSource otherSource in configuration.OtherSources)
            {
                warnings.AddRange(FindOverlaps(configuration, publicSource, otherSource));
            }
        }

        return warnings;
    }

    /// <summary>
    /// Finds every way in which the two sources may supply the same package.
    /// </summary>
    private static IEnumerable<NuGetSourceWarning> FindOverlaps(NuGetSourceConfiguration configuration,
        PackageSource publicSource, PackageSource otherSource)
    {
        if (!configuration.IsMappingEnabled)
        {
            return [CreateWarning(configuration, publicSource, otherSource, "", configuration.FindMappingFiles())];
        }

        PackageSourceMappingSourceItem? publicMapping = configuration.FindMapping(publicSource);
        PackageSourceMappingSourceItem? otherMapping = configuration.FindMapping(otherSource);

        if (publicMapping is null || otherMapping is null)
        {
            return [];
        }

        return FindSharedPatterns(configuration, publicSource, otherSource, publicMapping, otherMapping);
    }

    /// <summary>
    /// Finds the patterns that both mappings contain. NuGet only uses the most specific pattern that matches a package
    /// ID, so two sources can only supply the same package through a pattern that both of them map.
    /// </summary>
    /// <remarks>
    /// This also warns when the mappings of a third source cover every ID that the shared pattern matches. Detecting that
    /// would mean searching all possible package IDs, and an extra warning is safer than a missed one.
    /// </remarks>
    private static IEnumerable<NuGetSourceWarning> FindSharedPatterns(NuGetSourceConfiguration configuration,
        PackageSource publicSource, PackageSource otherSource, PackageSourceMappingSourceItem publicMapping,
        PackageSourceMappingSourceItem otherMapping)
    {
        foreach (PackagePatternItem pattern in publicMapping.Patterns.Where(item => CanMatchAPackageId(item.Pattern)))
        {
            PackagePatternItem? otherPattern = otherMapping.Patterns
                .FirstOrDefault(item => item.Pattern.EqualsIgnoreCase(pattern.Pattern));

            if (otherPattern is not null)
            {
                string mappingFiles = DescribeMappingFiles(pattern, otherPattern);

                yield return CreateWarning(configuration, publicSource, otherSource, pattern.Pattern, mappingFiles);
            }
        }
    }

    /// <summary>
    /// Returns whether <paramref name="pattern"/> matches at least one valid package ID, so that a mapping that can never
    /// apply, such as <c>Shared..*</c>, does not cause a warning.
    /// </summary>
    private static bool CanMatchAPackageId(string pattern)
    {
        return pattern.EndsWith('*')
            ? PackageIdValidator.IsValidPackageId(pattern[..^1] + "a")
            : PackageIdValidator.IsValidPackageId(pattern);
    }

    /// <summary>
    /// Lists the distinct configuration files in which the two matching patterns are defined.
    /// </summary>
    private static string DescribeMappingFiles(PackagePatternItem publicPattern, PackagePatternItem otherPattern)
    {
        string[] files =
        [
            NuGetSourceConfiguration.DescribeFile(publicPattern.ConfigPath),
            NuGetSourceConfiguration.DescribeFile(otherPattern.ConfigPath)
        ];

        return string.Join(", ", files.Distinct(StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Creates a warning for the two sources, including the files in which each of them is defined.
    /// </summary>
    private static NuGetSourceWarning CreateWarning(NuGetSourceConfiguration configuration, PackageSource publicSource,
        PackageSource otherSource, string pattern, string mappingFiles)
    {
        return new NuGetSourceWarning
        {
            PublicSource = publicSource.Name,
            OtherSource = otherSource.Name,
            PublicSourceFile = configuration.FindSourceFile(publicSource),
            OtherSourceFile = configuration.FindSourceFile(otherSource),
            Pattern = pattern,
            MappingFiles = mappingFiles
        };
    }
}
