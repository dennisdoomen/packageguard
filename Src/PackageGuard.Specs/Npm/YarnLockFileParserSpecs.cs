using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using Meziantou.Extensions.Logging.InMemory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Mockly;
using PackageGuard.Core;
using PackageGuard.Core.Npm;
using PackageGuard.Core.Package;
using Pathy;

namespace PackageGuard.Specs.Npm;

[TestClass]
public class YarnLockFileParserSpecs
{
    [TestMethod]
    public async Task Queues_the_packages_in_the_given_fetcher_so_their_download_counts_can_be_resolved()
    {
        // Arrange
        ChainablePath projectFolder = ChainablePath.Temp / Path.GetRandomFileName();
        Directory.CreateDirectory(projectFolder);
        ChainablePath yarnLockPath = projectFolder / "yarn.lock";
        File.WriteAllText(yarnLockPath,
            """
            # yarn lockfile v1

            yarn-spec-only-package@1.0.0:
              version "1.0.0"
              resolved "https://registry.npmjs.org/yarn-spec-only-package/-/yarn-spec-only-package-1.0.0.tgz"
            """);

        var mock = new HttpMock();
        mock.ForGet("https://api.npmjs.org/downloads/*")
            .RespondsWithContent("""{"downloads":42,"package":"yarn-spec-only-package"}""");

        mock.ForGet("https://registry.npmjs.org/yarn-spec-only-package").RespondsWithContent(
            """{"name":"yarn-spec-only-package","dist-tags":{"latest":"1.0.0"},"versions":{"1.0.0":{}}}""");

        var fetcher = new NpmRegistryMetadataFetcher(NullLogger.Instance, mock.GetClient());
        var parser = new YarnLockFileParser(fetcher, NullLogger.Instance);
        var packages = new PackageInfoCollection(NullLogger.Instance);

        try
        {
            // Act
            await parser.CollectPackageMetadata(yarnLockPath.ToString(), packages);
            await fetcher.ResolveDownloadCountsAsync();

            // Assert
            packages.Should().ContainSingle().Which.DownloadCount.Should().Be(42);
        }
        finally
        {
            projectFolder.DeleteFileOrDirectory();
        }
    }

    [TestMethod]
    public async Task Can_collect_package_metadata_from_yarn_lock_file()
    {
        // Arrange
        var loggingProvider = new InMemoryLoggerProvider();
        var testProject = ChainablePath.Current / "TestCases" / "Yarn1App";
        var yarnLockPath = (testProject / "yarn.lock").ToString();
        var projectPath = testProject.ToString();

        var loader = new YarnLockFileParser(new NpmRegistryMetadataFetcher(NullLogger.Instance), loggingProvider.CreateLogger(""));

        var packages = new PackageInfoCollection(loggingProvider.CreateLogger(""));

        // Act
        await loader.CollectPackageMetadata(yarnLockPath, packages);

        // Assert
        packages.Should().NotBeEmpty();

        var expressPackage = packages.FirstOrDefault(p => p.Name == "express");
        expressPackage.Should().NotBeNull();
        expressPackage!.Version.Should().Be("4.18.2");
        expressPackage.Source.Should().Be("npm");
        expressPackage.Projects.Should().Contain(projectPath);

        var lodashPackage = packages.FirstOrDefault(p => p.Name == "lodash");
        lodashPackage.Should().NotBeNull();
        lodashPackage!.Version.Should().Be("4.17.21");

        // Should include scoped package
        var babelPackage = packages.FirstOrDefault(p => p.Name == "@babel/core");
        babelPackage.Should().NotBeNull();
        babelPackage!.Version.Should().Be("7.23.0");
    }

    [TestMethod]
    public async Task Handles_nonexistent_yarn_lock_file_gracefully()
    {
        // Arrange
        var loggingProvider = new InMemoryLoggerProvider();
        var loader = new YarnLockFileParser(new NpmRegistryMetadataFetcher(NullLogger.Instance), loggingProvider.CreateLogger(""));

        var packages = new PackageInfoCollection(loggingProvider.CreateLogger(""));

        // Act
        await loader.CollectPackageMetadata("/nonexistent/yarn.lock", packages);

        // Assert - should not throw and should log warning
        packages.Should().BeEmpty();
        loggingProvider.Logs.Should().Contain(log => log.Message.Contains("not found"));
    }

    [TestMethod]
    public async Task Fetches_license_from_npm_registry_for_yarn_packages()
    {
        // Arrange
        var loggingProvider = new InMemoryLoggerProvider();
        var testProject = ChainablePath.Current / "TestCases" / "Yarn2App";
        var yarnLockPath = (testProject / "yarn-v2.lock").ToString();

        var loader = new YarnLockFileParser(new NpmRegistryMetadataFetcher(NullLogger.Instance), loggingProvider.CreateLogger(""));

        var packages = new PackageInfoCollection(loggingProvider.CreateLogger(""));

        // Act
        await loader.CollectPackageMetadata(yarnLockPath, packages);

        // Assert
        packages.Should().NotBeEmpty();

        // License should be fetched from NPM registry
        var expressPackage = packages.FirstOrDefault(p => p.Name == "express");
        expressPackage.Should().NotBeNull();
        expressPackage!.License.Should().NotBeNullOrEmpty();
    }

    [TestMethod]
    public async Task Can_collect_package_metadata_from_yarn_v2_lock_file()
    {
        // Arrange
        var loggingProvider = new InMemoryLoggerProvider();
        var testProject = ChainablePath.Current / "TestCases" / "Yarn2App";
        var yarnV2LockPath = (testProject / "yarn-v2.lock").ToString();
        var projectPath = testProject.ToString();

        var loader = new YarnLockFileParser(new NpmRegistryMetadataFetcher(NullLogger.Instance), loggingProvider.CreateLogger(""));

        var packages = new PackageInfoCollection(loggingProvider.CreateLogger(""));

        // Act
        await loader.CollectPackageMetadata(yarnV2LockPath, packages);

        // Assert
        packages.Should().NotBeEmpty();

        var expressPackage = packages.FirstOrDefault(p => p.Name == "express");
        expressPackage.Should().NotBeNull();
        expressPackage!.Version.Should().Be("4.18.2");
        expressPackage.Source.Should().Be("npm");
        expressPackage.Projects.Should().Contain(projectPath);

        var lodashPackage = packages.FirstOrDefault(p => p.Name == "lodash");
        lodashPackage.Should().NotBeNull();
        lodashPackage!.Version.Should().Be("4.17.21");

        // Should include scoped package
        var babelPackage = packages.FirstOrDefault(p => p.Name == "@babel/core");
        babelPackage.Should().NotBeNull();
        babelPackage!.Version.Should().Be("7.23.0");

        // License should be fetched from NPM registry
        expressPackage.License.Should().NotBeNullOrEmpty();
    }

    [TestMethod]
    public async Task Collects_install_scripts_and_artifact_integrity_from_yarn_v1()
    {
        // Arrange
        string lockFilePath = Path.GetTempFileName();
        await File.WriteAllTextAsync(lockFilePath,
            """
            # yarn lockfile v1
            yarn-with-scripts@1.2.3:
              version "1.2.3"
              resolved "https://registry.npmjs.org/yarn-with-scripts/-/yarn-with-scripts-1.2.3.tgz"
              integrity sha512-locked-artifact
            """);

        var mock = new HttpMock();
        mock.ForGet("https://registry.npmjs.org/*").RespondsWithContent(
            """{"versions":{"1.2.3":{"scripts":{"preinstall":"node prepare.js"}}}}""");
        var metadataFetcher = new NpmRegistryMetadataFetcher(NullLogger.Instance, mock.GetClient());
        var parser = new YarnLockFileParser(metadataFetcher, NullLogger.Instance);
        var packages = new PackageInfoCollection(NullLogger.Instance);

        try
        {
            // Act
            await parser.CollectPackageMetadata(lockFilePath, packages);

            // Assert
            PackageInfo package = packages.Should().ContainSingle().Subject;
            package.HasInstallScripts.Should().BeTrue();
            package.IntegrityHash.Should().Be("sha512-locked-artifact");
            package.ArtifactUrl.Should().Be("https://registry.npmjs.org/yarn-with-scripts/-/yarn-with-scripts-1.2.3.tgz");
            package.InstallScripts.Should().ContainSingle()
                .Which.Should().Be(new NpmInstallScript("preinstall", "node prepare.js"));
        }
        finally
        {
            File.Delete(lockFilePath);
        }
    }

    [TestMethod]
    public async Task A_yarn_v2_package_has_no_artifact_url()
    {
        // Arrange
        string lockFilePath = Path.GetTempFileName();
        await File.WriteAllTextAsync(lockFilePath,
            """
            __metadata:
              version: 6

            "yarn-two-package@npm:^1.2.3":
              version: 1.2.3
              resolution: "yarn-two-package@npm:1.2.3"
              checksum: locked-checksum
            """);

        var mock = new HttpMock();
        mock.ForGet("https://registry.yarnpkg.com/*").RespondsWithContent("""{"versions":{"1.2.3":{}}}""");
        var metadataFetcher = new NpmRegistryMetadataFetcher(NullLogger.Instance, mock.GetClient());
        var parser = new YarnLockFileParser(metadataFetcher, NullLogger.Instance);
        var packages = new PackageInfoCollection(NullLogger.Instance);

        try
        {
            // Act
            await parser.CollectPackageMetadata(lockFilePath, packages);

            // Assert
            PackageInfo package = packages.Should().ContainSingle().Subject;
            package.ArtifactUrl.Should().BeNull("Yarn v2 does not record where the artifact comes from");
            package.IntegrityHash.Should().Be("locked-checksum");
        }
        finally
        {
            File.Delete(lockFilePath);
        }
    }

    [TestMethod]
    public async Task Every_version_of_a_package_in_a_yarn_v1_lock_file_is_collected()
    {
        // Arrange
        string lockFilePath = Path.GetTempFileName();
        await File.WriteAllTextAsync(lockFilePath,
            """
            # yarn lockfile v1

            multi-version-package@^1.5.1:
              version "1.7.0"
              resolved "https://registry.yarnpkg.com/multi-version-package/-/multi-version-package-1.7.0.tgz"

            multi-version-package@^4.0.2:
              version "4.1.2"
              resolved "https://registry.yarnpkg.com/multi-version-package/-/multi-version-package-4.1.2.tgz"
            """);

        var mock = new HttpMock();
        mock.ForGet("https://registry.yarnpkg.com/*").RespondsWithContent(
            """{"versions":{"1.7.0":{},"4.1.2":{}}}""");
        var metadataFetcher = new NpmRegistryMetadataFetcher(NullLogger.Instance, mock.GetClient());
        var parser = new YarnLockFileParser(metadataFetcher, NullLogger.Instance);
        var packages = new PackageInfoCollection(NullLogger.Instance);

        try
        {
            // Act
            await parser.CollectPackageMetadata(lockFilePath, packages);

            // Assert
            packages.Select(package => (package.Name, package.Version)).Should().BeEquivalentTo(
            [
                ("multi-version-package", "1.7.0"),
                ("multi-version-package", "4.1.2")
            ]);
        }
        finally
        {
            File.Delete(lockFilePath);
        }
    }

    [TestMethod]
    public async Task Every_version_of_a_package_in_a_yarn_v2_lock_file_is_collected()
    {
        // Arrange
        string lockFilePath = Path.GetTempFileName();
        await File.WriteAllTextAsync(lockFilePath,
            """
            __metadata:
              version: 6

            "multi-version-package@npm:^1.5.1":
              version: 1.7.0
              resolution: "multi-version-package@npm:1.7.0"

            "multi-version-package@npm:^4.0.2":
              version: 4.1.2
              resolution: "multi-version-package@npm:4.1.2"
            """);

        var mock = new HttpMock();
        mock.ForGet("https://registry.yarnpkg.com/*").RespondsWithContent(
            """{"versions":{"1.7.0":{},"4.1.2":{}}}""");
        var metadataFetcher = new NpmRegistryMetadataFetcher(NullLogger.Instance, mock.GetClient());
        var parser = new YarnLockFileParser(metadataFetcher, NullLogger.Instance);
        var packages = new PackageInfoCollection(NullLogger.Instance);

        try
        {
            // Act
            await parser.CollectPackageMetadata(lockFilePath, packages);

            // Assert
            packages.Select(package => (package.Name, package.Version)).Should().BeEquivalentTo(
            [
                ("multi-version-package", "1.7.0"),
                ("multi-version-package", "4.1.2")
            ]);
        }
        finally
        {
            File.Delete(lockFilePath);
        }
    }

    [TestMethod]
    public async Task An_aliased_package_in_a_yarn_v1_lock_file_is_collected_under_its_real_name()
    {
        // Arrange
        string lockFilePath = Path.GetTempFileName();
        await File.WriteAllTextAsync(lockFilePath,
            """
            # yarn lockfile v1

            "package-alias@npm:real-package@^4.2.0", real-package@^4.1.0:
              version "4.2.3"
              resolved "https://registry.yarnpkg.com/real-package/-/real-package-4.2.3.tgz"

            "scoped-alias@npm:@scope/real-package@^7.0.0":
              version "7.0.0"
              resolved "https://registry.yarnpkg.com/@scope/real-package/-/real-package-7.0.0.tgz"
            """);

        var mock = new HttpMock();
        mock.ForGet("https://registry.yarnpkg.com/*").RespondsWithContent(
            """{"versions":{"4.2.3":{},"7.0.0":{}}}""");
        var metadataFetcher = new NpmRegistryMetadataFetcher(NullLogger.Instance, mock.GetClient());
        var parser = new YarnLockFileParser(metadataFetcher, NullLogger.Instance);
        var packages = new PackageInfoCollection(NullLogger.Instance);

        try
        {
            // Act
            await parser.CollectPackageMetadata(lockFilePath, packages);

            // Assert
            packages.Select(package => (package.Name, package.Version)).Should().BeEquivalentTo(
            [
                ("real-package", "4.2.3"),
                ("@scope/real-package", "7.0.0")
            ]);
        }
        finally
        {
            File.Delete(lockFilePath);
        }
    }

    [TestMethod]
    public async Task An_aliased_package_in_a_yarn_v2_lock_file_is_collected_under_its_real_name()
    {
        // Arrange
        string lockFilePath = Path.GetTempFileName();
        await File.WriteAllTextAsync(lockFilePath,
            """
            __metadata:
              version: 6

            "package-alias@npm:real-package@^4.2.0, real-package@npm:^4.1.0":
              version: 4.2.3
              resolution: "real-package@npm:4.2.3"

            "scoped-alias@npm:@scope/real-package@^7.0.0":
              version: 7.0.0
              resolution: "@scope/real-package@npm:7.0.0"
            """);

        var mock = new HttpMock();
        mock.ForGet("https://registry.yarnpkg.com/*").RespondsWithContent(
            """{"versions":{"4.2.3":{},"7.0.0":{}}}""");
        var metadataFetcher = new NpmRegistryMetadataFetcher(NullLogger.Instance, mock.GetClient());
        var parser = new YarnLockFileParser(metadataFetcher, NullLogger.Instance);
        var packages = new PackageInfoCollection(NullLogger.Instance);

        try
        {
            // Act
            await parser.CollectPackageMetadata(lockFilePath, packages);

            // Assert
            packages.Select(package => (package.Name, package.Version)).Should().BeEquivalentTo(
            [
                ("real-package", "4.2.3"),
                ("@scope/real-package", "7.0.0")
            ]);
        }
        finally
        {
            File.Delete(lockFilePath);
        }
    }
}
