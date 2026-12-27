using System;
using System.IO;
using System.Threading.Tasks;
using FluentAssertions;
using JetBrains.Annotations;
using MemoryPack;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NuGet.Configuration;
using NuGet.Protocol.Core.Types;
using PackageGuard.Core;
using PackageGuard.Core.Npm;
using PackageGuard.Core.Package;
using Pathy;

namespace PackageGuard.Specs;

[TestClass]
public class PackageInfoSpecs
{
    // Not under the current directory, because other specs change it while specs run in parallel
    private readonly string cachePath = ChainablePath.Temp / $"packageguard-{Guid.NewGuid():N}.bin";

    [TestMethod]
    public void Can_match_on_case_insensitive_name_only()
    {
        // Arrange
        var package = new PackageInfo
        {
            Name = "Bogus",
            Version = "1.0.0",
        };

        // Act
        bool isMatch = package.SatisfiesRange("bogus", "1.0.0");

        // Assert
        isMatch.Should().BeTrue();
    }

    [TestMethod]
    public void Can_match_without_version()
    {
        // Arrange
        var package = new PackageInfo
        {
            Name = "Bogus",
            Version = "1.0.0",
        };

        // Act
        bool isMatch = package.SatisfiesRange("Bugos");

        // Assert
        isMatch.Should().BeFalse();
    }

    [TestMethod]
    public void An_exact_version_must_match()
    {
        // Arrange
        var package = new PackageInfo
        {
            Name = "Bogus",
            Version = "2.0.0",
        };

        // Act
        bool isMatch = package.SatisfiesRange("Bugos", "2.0.1");

        // Assert
        isMatch.Should().BeFalse();
    }

    [TestMethod]
    public void An_exact_version_matches()
    {
        // Arrange
        var package = new PackageInfo
        {
            Name = "Bogus",
            Version = "2.0.1",
        };

        // Act
        bool isMatch = package.SatisfiesRange("Bugos", "2.0.1");

        // Assert
        isMatch.Should().BeFalse();
    }

    [TestMethod]
    public void Can_use_an_exclusive_range()
    {
        // Arrange
        var package = new PackageInfo
        {
            Name = "Bogus",
            Version = "2.0.0",
        };

        // Act
        bool isMatch = package.SatisfiesRange("Bugos", "[1.0.0,2.0.0)");

        // Assert
        isMatch.Should().BeFalse();
    }

    [TestMethod]
    public void Can_use_an_inclusive_range()
    {
        // Arrange
        var package = new PackageInfo
        {
            Name = "Bogus",
            Version = "2.0.0",
        };

        // Act
        bool isMatch = package.SatisfiesRange("Bogus", "[1.0.0,2.0.0]");

        // Assert
        isMatch.Should().BeTrue();
    }

    [TestMethod]
    public async Task Loading_the_cache_keeps_the_collection_empty()
    {
        // Arrange
        var priorCollection = new PackageInfoCollection(NullLogger.Instance)
        {
            new PackageInfo
            {
                Name = "Bogus",
                Version = "2.0.0",
            }
        };

        await priorCollection.WriteToCache(cachePath);

        var currentCollection = new PackageInfoCollection(NullLogger.Instance);

        // Act
        await currentCollection.TryInitializeFromCache(cachePath);

        // Assert
        currentCollection.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Can_fetch_information_from_the_cache()
    {
        // Arrange
        var source = new SourceRepository(new PackageSource("https://nuget.org"), Array.Empty<INuGetResourceProvider>());

        var priorCollection = new PackageInfoCollection(NullLogger.Instance)
        {
            new PackageInfo
            {
                Name = "Bogus",
                Version = "2.0.0",
                SourceUrl = source.PackageSource.Source,
            }
        };

        await priorCollection.WriteToCache(cachePath);

        // Act
        var currentCollection = new PackageInfoCollection(NullLogger.Instance);
        await currentCollection.TryInitializeFromCache(cachePath);

        // Assert
        PackageInfo package = currentCollection.Find("Bogus", "2.0.0", [source]);
        package.Should().NotBeNull();

        currentCollection.Should().Contain(x => x.IsUsed && x.Name == "Bogus" && x.Version == "2.0.0");
    }

    [TestMethod]
    public async Task An_unused_package_is_removed_from_the_cache()
    {
        // Arrange
        var source = new SourceRepository(new PackageSource("https://nuget.org"), Array.Empty<INuGetResourceProvider>());

        var existingPackage = new PackageInfo
        {
            Name = "Bogus",
            Version = "2.0.0",
            SourceUrl = source.PackageSource.Source,
        };

        var priorCollection = new PackageInfoCollection(NullLogger.Instance)
        {
            existingPackage
        };

        existingPackage.IsUsed = false;

        await priorCollection.WriteToCache(cachePath);

        // Act
        var currentCollection = new PackageInfoCollection(NullLogger.Instance);
        await currentCollection.TryInitializeFromCache(cachePath);

        // Assert
        PackageInfo package = currentCollection.Find("Bogus", "2.0.0", [source]);
        package.Should().BeNull();
    }

    [TestMethod]
    public async Task Can_fetch_enriched_risk_information_from_the_cache()
    {
        // Arrange
        var source = new SourceRepository(new PackageSource("https://nuget.org"), Array.Empty<INuGetResourceProvider>());

        var priorCollection = new PackageInfoCollection(NullLogger.Instance)
        {
            new PackageInfo
            {
                Name = "Bogus",
                Version = "2.0.0",
                SourceUrl = source.PackageSource.Source,
                HasValidatedLicenseUrl = true,
                HasValidLicenseUrl = true,
                VulnerabilityCount = 2,
                MaxVulnerabilitySeverity = 8.2,
                HasOsvRiskData = true,
                IsPackageSigned = true,
                HasTrustedPackageSignature = true,
                HasSigningRiskData = true,
                ContributorCount = 5,
                HasGitHubRiskData = true,
                HasReadme = true,
                HasSecurityPolicy = true,
                SupportedTargetFrameworks = ["net8.0"],
                HasModernTargetFrameworkSupport = true,
                HasNativeBinaryAssets = false,
                DownloadCount = 1234,
                LatestStableVersion = "2.0.1"
            }
        };

        await priorCollection.WriteToCache(cachePath);

        // Act
        var currentCollection = new PackageInfoCollection(NullLogger.Instance);
        await currentCollection.TryInitializeFromCache(cachePath);
        PackageInfo package = currentCollection.Find("Bogus", "2.0.0", [source]);

        // Assert
        package.Should().NotBeNull();
        package.HasValidatedLicenseUrl.Should().BeTrue();
        package.HasValidLicenseUrl.Should().BeTrue();
        package.VulnerabilityCount.Should().Be(2);
        package.MaxVulnerabilitySeverity.Should().Be(8.2);
        package.HasOsvRiskData.Should().BeTrue();
        package.IsPackageSigned.Should().BeTrue();
        package.HasTrustedPackageSignature.Should().BeTrue();
        package.HasSigningRiskData.Should().BeTrue();
        package.ContributorCount.Should().Be(5);
        package.HasGitHubRiskData.Should().BeTrue();
        package.HasReadme.Should().BeTrue();
        package.HasSecurityPolicy.Should().BeTrue();
        package.SupportedTargetFrameworks.Should().ContainSingle().Which.Should().Be("net8.0");
        package.HasModernTargetFrameworkSupport.Should().BeTrue();
        package.HasNativeBinaryAssets.Should().BeFalse();
        package.DownloadCount.Should().Be(1234);
        package.LatestStableVersion.Should().Be("2.0.1");
    }

    [TestMethod]
    public async Task Report_risk_ignores_stale_cached_packages()
    {
        // Arrange
        var source = new SourceRepository(new PackageSource("https://nuget.org"), Array.Empty<INuGetResourceProvider>());

        PackageInfo[] cachedPackages =
        [
            new()
            {
                Name = "Bogus",
                Version = "2.0.0",
                SourceUrl = source.PackageSource.Source,
                CacheUpdatedAt = DateTimeOffset.UtcNow.AddHours(-30)
            }
        ];

        await using (FileStream fileStream = new(cachePath, FileMode.Create, FileAccess.Write))
        {
            await MemoryPackSerializer.SerializeAsync(fileStream, cachedPackages);
        }

        // Act
        var currentCollection = new PackageInfoCollection(NullLogger.Instance, new AnalyzerSettings
        {
            ReportRisk = true,
            RiskCacheMaxAge = TimeSpan.FromHours(24)
        });

        await currentCollection.TryInitializeFromCache(cachePath);
        PackageInfo package = currentCollection.Find("Bogus", "2.0.0", [source]);

        // Assert
        package.Should().BeNull();
    }

    [TestMethod]
    public async Task Report_risk_can_force_refresh_of_cached_packages()
    {
        // Arrange
        var source = new SourceRepository(new PackageSource("https://nuget.org"), Array.Empty<INuGetResourceProvider>());

        var priorCollection = new PackageInfoCollection(NullLogger.Instance)
        {
            new PackageInfo
            {
                Name = "Bogus",
                Version = "2.0.0",
                SourceUrl = source.PackageSource.Source
            }
        };

        await priorCollection.WriteToCache(cachePath);

        // Act
        var currentCollection = new PackageInfoCollection(NullLogger.Instance, new AnalyzerSettings
        {
            ReportRisk = true,
            RefreshRiskCache = true
        });

        await currentCollection.TryInitializeFromCache(cachePath);
        PackageInfo package = currentCollection.Find("Bogus", "2.0.0", [source]);

        // Assert
        package.Should().BeNull();
    }

    [TestMethod]
    public async Task Read_only_cache_reuses_expired_cached_packages()
    {
        // Arrange
        var source = new SourceRepository(new PackageSource("https://nuget.org"), Array.Empty<INuGetResourceProvider>());

        PackageInfo[] cachedPackages =
        [
            new()
            {
                Name = "Bogus",
                Version = "2.0.0",
                SourceUrl = source.PackageSource.Source,
                CacheUpdatedAt = DateTimeOffset.UtcNow.AddDays(-30)
            }
        ];

        await using (FileStream fileStream = new(cachePath, FileMode.Create, FileAccess.Write))
        {
            await MemoryPackSerializer.SerializeAsync(fileStream, cachedPackages);
        }

        // Act
        var currentCollection = new PackageInfoCollection(NullLogger.Instance, new AnalyzerSettings
        {
            ReportRisk = true,
            ReadOnlyCache = true,
            RefreshRiskCache = true,
            RiskCacheMaxAge = TimeSpan.FromHours(24)
        });

        await currentCollection.TryInitializeFromCache(cachePath);

        // Assert
        currentCollection.Find("Bogus", "2.0.0", [source]).Should().NotBeNull();
    }

    [TestMethod]
    public void Adding_the_same_package_twice_reuses_the_canonical_instance()
    {
        // Arrange
        var collection = new PackageInfoCollection(NullLogger.Instance);

        var original = collection.Add(new PackageInfo
        {
            Name = "Bogus",
            Version = "2.0.0",
            Source = "nuget.org",
            SourceUrl = "https://nuget.org"
        });

        original.TrackAsUsedInProject("ProjectA");

        // Act
        var duplicate = collection.Add(new PackageInfo
        {
            Name = "Bogus",
            Version = "2.0.0",
            Source = "nuget.org",
            SourceUrl = "https://nuget.org"
        });

        duplicate.TrackAsUsedInProject("ProjectB");

        // Assert
        duplicate.Should().BeSameAs(original);
        collection.Should().ContainSingle();
        collection.GetAllUsedPackages().Should().ContainSingle().Which.Projects.Should().BeEquivalentTo("ProjectA", "ProjectB");
    }

    [TestMethod]
    public void Adding_the_same_package_with_a_different_artifact_flags_conflicting_artifacts()
    {
        // Arrange
        var collection = new PackageInfoCollection(NullLogger.Instance);
        PackageInfo Create(string integrityHash) => new()
        {
            Name = "bogus",
            Version = "1.0.0",
            Source = "npm",
            SourceUrl = "https://registry.npmjs.org",
            IntegrityHash = integrityHash
        };

        var original = collection.Add(Create("sha512-first"));
        original.TrackAsUsedInProject("ProjectA");

        // Act
        var merged = collection.Add(Create("sha512-second"));

        // Assert
        merged.Should().BeSameAs(original);
        merged.IntegrityHash.Should().Be("sha512-first");
        merged.HasConflictingArtifacts.Should().BeTrue();
    }

    [TestMethod]
    public async Task Reuses_cached_install_script_evidence_for_the_same_artifact()
    {
        // Arrange
        PackageInfo Create(string integrityHash, bool? hasScripts) => new()
        {
            Name = "bogus",
            Version = "1.0.0",
            Source = "npm",
            SourceUrl = "https://registry.npmjs.org",
            IntegrityHash = integrityHash,
            HasInstallScripts = hasScripts
        };

        var prior = new PackageInfoCollection(NullLogger.Instance);
        var cachedEntry = prior.Add(Create("sha512-first", true));
        cachedEntry.InstallScripts = [new NpmInstallScript("postinstall", "node setup.js")];
        await prior.WriteToCache(cachePath);

        var current = new PackageInfoCollection(NullLogger.Instance);
        await current.TryInitializeFromCache(cachePath);

        // Act
        var package = current.Add(Create("sha512-first", null));

        // Assert
        package.HasInstallScripts.Should().BeTrue();
        package.InstallScripts.Should().Equal(new NpmInstallScript("postinstall", "node setup.js"));
    }

    [TestMethod]
    public async Task Does_not_reuse_cached_install_script_evidence_for_a_different_artifact()
    {
        // Arrange
        var prior = new PackageInfoCollection(NullLogger.Instance);
        var cachedEntry = prior.Add(new PackageInfo
        {
            Name = "bogus",
            Version = "1.0.0",
            Source = "npm",
            SourceUrl = "https://registry.npmjs.org",
            IntegrityHash = "sha512-first",
            HasInstallScripts = true
        });
        cachedEntry.InstallScripts = [new NpmInstallScript("postinstall", "node setup.js")];
        await prior.WriteToCache(cachePath);

        var current = new PackageInfoCollection(NullLogger.Instance);
        await current.TryInitializeFromCache(cachePath);

        // Act
        var package = current.Add(new PackageInfo
        {
            Name = "bogus",
            Version = "1.0.0",
            Source = "npm",
            SourceUrl = "https://registry.npmjs.org",
            IntegrityHash = "sha512-second"
        });

        // Assert
        package.HasInstallScripts.Should().BeNull();
        package.InstallScripts.Should().BeEmpty();
        package.IntegrityHash.Should().Be("sha512-second");
        package.HasConflictingArtifacts.Should().BeFalse();
    }

    [TestMethod]
    public async Task A_cache_from_before_install_scripts_were_recorded_remains_usable()
    {
        // Arrange
        LegacyPackageInfo[] cachedPackages =
        [
            new()
            {
                Name = "express",
                Version = "4.18.2",
                License = "MIT",
                Source = "npm",
                SourceUrl = "https://registry.npmjs.org"
            }
        ];

        await File.WriteAllBytesAsync(cachePath, MemoryPackSerializer.Serialize(cachedPackages));

        var collection = new PackageInfoCollection(NullLogger.Instance);
        await collection.TryInitializeFromCache(cachePath);

        // Act
        PackageInfo package = collection.Add(new PackageInfo
        {
            Name = "express",
            Version = "4.18.2",
            Source = "npm",
            SourceUrl = "https://registry.npmjs.org"
        });

        // Assert
        package.License.Should().Be("MIT");
        package.InstallScripts.Should().BeEmpty();
    }

    [TestMethod]
    public void Dependency_keys_use_the_package_ecosystem_instead_of_the_feed_name()
    {
        // Arrange
        var nugetPackage = new PackageInfo
        {
            Name = "System.IO",
            Version = "4.3.0",
            Source = "nuget.org",
            SourceUrl = "https://api.nuget.org/v3/index.json"
        };

        var npmPackage = new PackageInfo
        {
            Name = "express",
            Version = "4.18.2",
            Source = "npm",
            SourceUrl = "https://registry.npmjs.org/express/-/express-4.18.2.tgz"
        };

        // Act / Assert
        nugetPackage.CreatePackageKey().Should().Be("nuget|System.IO|4.3.0");
        npmPackage.CreatePackageKey().Should().Be("npm|express|4.18.2");
    }
}

/// <summary>
/// The first members of a package in a cache file that was written before install scripts were recorded.
/// </summary>
[MemoryPackable]
[UsedImplicitly(ImplicitUseTargetFlags.WithMembers)]
internal sealed partial class LegacyPackageInfo
{
    public string Name { get; set; } = "";
    public string Version { get; set; } = "";
    public string License { get; set; }
    public LicenseEvidence LicenseEvidence { get; set; }
    public string LicenseUrl { get; set; }
    public string Source { get; set; } = "";
    public string SourceUrl { get; set; } = "";
}
