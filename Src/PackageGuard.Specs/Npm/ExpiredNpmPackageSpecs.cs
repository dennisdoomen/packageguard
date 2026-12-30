using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PackageGuard.Core;
using PackageGuard.Core.Npm;
using PackageGuard.Core.Package;
using Pathy;

namespace PackageGuard.Specs.Npm;

[TestClass]
[DoNotParallelize]
public class ExpiredNpmPackageSpecs
{
    private const string TarballUrl = "https://registry.npmjs.org/@some/bogus/-/bogus-2.0.0.tgz";

    private readonly ChainablePath directory = ChainablePath.Temp / $"packageguard-{Guid.NewGuid():N}";

    [TestInitialize]
    public void Initialize()
    {
        NpmRegistryMetadataFetcher.ClearPackumentCache();
        Directory.CreateDirectory(directory);
    }

    [TestCleanup]
    public void Cleanup()
    {
        NpmRegistryMetadataFetcher.ClearPackumentCache();
        Directory.Delete(directory, recursive: true);
    }

    [TestMethod]
    public async Task The_license_is_kept_when_the_registry_is_unavailable()
    {
        // Arrange
        PackageInfoCollection packages = await LoadExpiredCache(package => package.License = "MIT");

        string lockFilePath = directory / "yarn.lock";
        await File.WriteAllTextAsync(lockFilePath,
            $"""
             # yarn lockfile v1

             "@some/bogus@^2.0.0":
               version "2.0.0"
               resolved "{TarballUrl}"
             """);

        using var server = new StubbedNpmServer(packument: null, downloads: null);
        var parser = new YarnLockFileParser(server.CreateFetcher(), NullLogger.Instance);

        // Act
        await parser.CollectPackageMetadata(lockFilePath, packages);

        // Assert
        packages.Should().ContainSingle().Which.License.Should().Be("MIT");
    }

    [TestMethod]
    public async Task The_download_count_is_kept_when_the_downloads_api_is_unavailable()
    {
        // Arrange
        PackageInfoCollection packages = await LoadExpiredCache(package => package.DownloadCount = 500);
        string lockFilePath = await WriteNpmLockFile();

        using var server = new StubbedNpmServer(packument: """{"versions":{"2.0.0":{}}}""", downloads: null);
        NpmRegistryMetadataFetcher fetcher = server.CreateFetcher();
        var parser = new NpmLockFileParser(fetcher, NullLogger.Instance);

        // Act
        await parser.CollectPackageMetadata(lockFilePath, packages);
        await fetcher.ResolveDownloadCountsAsync();

        // Assert
        packages.Should().ContainSingle().Which.DownloadCount.Should().Be(500);
    }

    [TestMethod]
    public async Task Outdated_metadata_is_replaced_even_if_nothing_is_missing()
    {
        // Arrange
        PackageInfoCollection packages = await LoadExpiredCache(package =>
        {
            package.LatestStableVersion = "2.0.0";
            package.DownloadCount = 500;
            package.IsDeprecated = true;
            package.VersionUpdateLagDays = 10;
        });

        string lockFilePath = await WriteNpmLockFile();

        using var server = new StubbedNpmServer(
            packument: """{"dist-tags":{"latest":"3.0.0"},"versions":{"2.0.0":{}}}""",
            downloads: """{"downloads":9999}""");

        NpmRegistryMetadataFetcher fetcher = server.CreateFetcher();
        var parser = new NpmLockFileParser(fetcher, NullLogger.Instance);

        // Act
        await parser.CollectPackageMetadata(lockFilePath, packages);
        await fetcher.ResolveDownloadCountsAsync();

        // Assert
        packages.Should().ContainSingle().Which.Should().BeEquivalentTo(new
        {
            LatestStableVersion = "3.0.0",
            IsMajorVersionBehindLatest = true,
            DownloadCount = 9999L,
            IsDeprecated = (bool?)null,
            VersionUpdateLagDays = (double?)null
        });
    }

    [TestMethod]
    public async Task The_download_count_of_a_package_that_is_listed_twice_is_requested_only_once()
    {
        // Arrange
        var package = new PackageInfo { Name = "@some/bogus", Version = "2.0.0", Source = "npm", SourceUrl = TarballUrl };

        using var server = new StubbedNpmServer(
            packument: """{"versions":{"2.0.0":{}}}""", downloads: """{"downloads":9999}""");

        NpmRegistryMetadataFetcher fetcher = server.CreateFetcher();
        await fetcher.FetchMetadataAsync(package);
        await fetcher.FetchMetadataAsync(package);

        // Act
        await fetcher.ResolveDownloadCountsAsync();

        // Assert
        server.RequestedHosts.Should().ContainSingle(host => host == "api.npmjs.org");
    }

    /// <summary>
    /// Returns a collection that loaded a cache in which nothing of the package is missing, but its risk data has expired.
    /// </summary>
    private async Task<PackageInfoCollection> LoadExpiredCache(Action<PackageInfo> configure)
    {
        var cachedPackage = new PackageInfo
        {
            Name = "@some/bogus",
            Version = "2.0.0",
            Source = "npm",
            SourceUrl = TarballUrl,
            License = "MIT",
            LicenseUrl = "https://github.com/some/bogus/blob/master/LICENSE",
            RepositoryUrl = "https://github.com/some/bogus",
            HasInstallScripts = false,
            CacheUpdatedAt = DateTimeOffset.UtcNow.AddDays(-3)
        };

        configure(cachedPackage);

        string cachePath = directory / "cache.bin";
        await new PackageInfoCollection(NullLogger.Instance) { cachedPackage }.WriteToCache(cachePath);

        var packages = new PackageInfoCollection(NullLogger.Instance, new AnalyzerSettings
        {
            ReportRisk = true,
            RiskCacheMaxAge = TimeSpan.FromHours(24)
        });

        await packages.TryInitializeFromCache(cachePath);
        return packages;
    }

    private async Task<string> WriteNpmLockFile()
    {
        string lockFilePath = directory / "package-lock.json";
        await File.WriteAllTextAsync(lockFilePath,
            $$"""
              {
                "packages": {
                  "node_modules/@some/bogus": { "version": "2.0.0", "resolved": "{{TarballUrl}}", "license": "MIT" }
                }
              }
              """);

        return lockFilePath;
    }

    /// <summary>
    /// Answers for the npm registry and its downloads API, where <c>null</c> means that the service is unavailable.
    /// </summary>
    private sealed class StubbedNpmServer(string packument, string downloads) : HttpMessageHandler
    {
        public List<string> RequestedHosts { get; } = [];

        public NpmRegistryMetadataFetcher CreateFetcher() => new(NullLogger.Instance, new HttpClient(this));

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestedHosts.Add(request.RequestUri!.Host);

            string body = request.RequestUri.Host == "api.npmjs.org" ? downloads : packument;
            return Task.FromResult(body is null
                ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
        }
    }
}
