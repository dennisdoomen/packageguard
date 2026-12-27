using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PackageGuard.Core;
using PackageGuard.Core.CSharp;
using PackageGuard.Core.Npm;
using PackageGuard.Core.Package;
using PackageGuard.Core.Policy;
using PackageGuard.Specs.Common;
using Pathy;

namespace PackageGuard.Specs.Npm;

[TestClass]
public class ProjectAnalyzerSpecs
{
    private readonly LicenseFetcher licenseFetcher =
        new(NullLogger.Instance, Environment.GetEnvironmentVariable("GITHUB_API_KEY"));

    [TestMethod]
    public async Task Can_analyze_npm_projects()
    {
        // Arrange
        var project = ChainablePath.Current / "TestCases" / "NpmApp";

        // Act
        var analyzer = new ProjectAnalyzer(licenseFetcher)
        {
            Logger = ConsoleTestLogger.Create("Test")
        };

        // Act
        var violations = await analyzer.ExecuteAnalysis(project, new AnalyzerSettings(), _ => new ProjectPolicy
        {
            AllowList = new AllowList
            {
                Licenses = ["not-mit"]
            },
        });

        // Assert
        violations.Should().ContainEquivalentOf(new
        {
            FeedName = "npm",
            FeedUrl = "https://registry.npmjs.org/cookie/-/cookie-0.5.0.tgz",
            License = "MIT",
            PackageId = "cookie",
            Version = "0.5.0"
        });
    }

    [TestMethod]
    public async Task Does_not_look_up_download_counts_when_no_risk_is_scored()
    {
        // Arrange
        var project = ChainablePath.Current / "TestCases" / "NpmApp";

        var analyzer = new ProjectAnalyzer(licenseFetcher)
        {
            Logger = ConsoleTestLogger.Create("Test")
        };

        // Act
        AnalysisResult result = await analyzer.ExecuteAnalysisWithRisk(project, new AnalyzerSettings(),
            _ => new ProjectPolicy { AllowList = new AllowList { Licenses = ["MIT"] } });

        // Assert
        result.Packages.Should().Contain(package => package.Source == "npm" && package.License != null);
        result.Packages.Should().OnlyContain(package => package.DownloadCount == null,
            "only the risk score uses the download counts");
    }

    [TestMethod]
    public async Task Can_analyze_npm_projects_without_lock_file()
    {
        // Arrange
        var project = ChainablePath.Current / "TestCases" / "NpmAppWithoutLockFile";
        project.GlobFiles("*-lock.json", "node_modules\\**").DeleteFileOrDirectory();

        // Act
        var analyzer = new ProjectAnalyzer(licenseFetcher)
        {
            Logger = ConsoleTestLogger.Create("Test")
        };

        // Act
        var violations = await analyzer.ExecuteAnalysis(project, new AnalyzerSettings(), _ => new ProjectPolicy
        {
            AllowList = new AllowList
            {
                Licenses = ["mit", "apache-2.0"]
            },
        });

        // Assert
        violations.Should().ContainEquivalentOf(new
        {
            FeedName = "npm",
            FeedUrl = "https://registry.npmjs.org/inherits/-/inherits-2.0.4.tgz",
            License = "ISC",
            PackageId = "inherits",
            Version = "2.0.4"
        });
    }

    [TestMethod]
    public async Task Will_safely_ignore_a_missing_lock_file()
    {
        // Arrange
        var project = ChainablePath.Current / "TestCases" / "NpmAppWithoutLockFile";
        project.GlobFiles("*-lock.json", "node_modules\\**").DeleteFileOrDirectory();

        // Act
        var analyzer = new ProjectAnalyzer(licenseFetcher)
        {
            Logger = ConsoleTestLogger.Create("Test")
        };

        // Act
        AnalyzerSettings settings = new()
        {
            SkipRestore = true
        };

        var violations = await analyzer.ExecuteAnalysis(project, settings, _ => new ProjectPolicy
        {
            AllowList = new AllowList
            {
                Licenses = ["mit", "apache-2.0"]
            },
        });

        // Assert
        violations.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Can_fetch_the_npm_license_information_if_the_lock_file_did_not_contain_it()
    {
        // Arrange
        var project = ChainablePath.Current / "TestCases" / "NpmAppNoLicense";

        // Act
        var analyzer = new ProjectAnalyzer(licenseFetcher)
        {
            Logger = ConsoleTestLogger.Create("Test")
        };

        // Act
        var violations = await analyzer.ExecuteAnalysis(project, new AnalyzerSettings
        {
            SkipRestore = true
        }, _ => new ProjectPolicy
        {
            AllowList = new AllowList
            {
                Licenses = ["not-mit"]
            }
        });

        // Assert
        violations.Should().ContainEquivalentOf(new
        {
            FeedName = "npm",
            FeedUrl = "https://registry.npmjs.org/is-number/-/is-number-7.0.0.tgz",
            License = "MIT",
            PackageId = "is-number",
            Version = "7.0.0"
        });
    }

    [TestMethod]
    public async Task Can_analyze_yarn_projects()
    {
        // Arrange
        var project = ChainablePath.Current / "TestCases" / "YarnApp";
        var analyzer = new ProjectAnalyzer(licenseFetcher)
        {
            Logger = ConsoleTestLogger.Create("Test")
        };

        // Act
        var violations = await analyzer.ExecuteAnalysis(project, new AnalyzerSettings
        {
            NpmPackageManager = NpmPackageManager.Yarn,
        }, _ => new ProjectPolicy
        {
            AllowList = new AllowList
            {
                Licenses = ["not-mit"]
            }
        });

        // Assert
        violations.Should().ContainEquivalentOf(new
        {
            FeedName = "npm",
            FeedUrl = "https://registry.yarnpkg.com/debug/-/debug-2.6.9.tgz#5d128515df134ff327e90a4c93f4e077a536341f",
            License = "MIT",
            PackageId = "debug",
            Version = "2.6.9"
        });
    }

    [TestMethod]
    public async Task Finds_the_yarn_lock_file_next_to_an_explicitly_specified_solution_file()
    {
        // Arrange
        string directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);

        try
        {
            var source = ChainablePath.Current / "TestCases" / "YarnApp";
            File.Copy(source / "package.json", Path.Combine(directory, "package.json"));
            File.Copy(source / "yarn.lock", Path.Combine(directory, "yarn.lock"));
            File.WriteAllText(Path.Combine(directory, "First.slnx"), "<Solution />");
            File.WriteAllText(Path.Combine(directory, "Second.slnx"), "<Solution />");

            var logger = ConsoleTestLogger.Create("Test");
            var settings = new AnalyzerSettings();
            var packages = new PackageInfoCollection(logger, settings);
            var strategy = new NpmProjectAnalysisStrategy(_ => new ProjectPolicy(), logger);

            // Act
            await strategy.ExecuteAnalysis(Path.Combine(directory, "First.slnx"), settings, packages);

            // Assert
            settings.NpmPackageManager.Should().Be(NpmPackageManager.Yarn);
            packages.Should().Contain(p => p.Name == "debug" && p.Version == "2.6.9");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("package.json")]
    [DataRow("yarn.lock")]
    public async Task Finds_the_npm_project_at_an_explicitly_specified_path(string fileName)
    {
        // Arrange
        string root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        string solutionDirectory = Path.Combine(root, "backend");
        string npmDirectory = Path.Combine(root, "frontend");
        Directory.CreateDirectory(solutionDirectory);
        Directory.CreateDirectory(npmDirectory);

        try
        {
            var source = ChainablePath.Current / "TestCases" / "YarnApp";
            File.Copy(source / "package.json", Path.Combine(npmDirectory, "package.json"));
            File.Copy(source / "yarn.lock", Path.Combine(npmDirectory, "yarn.lock"));
            File.WriteAllText(Path.Combine(solutionDirectory, "My.slnx"), "<Solution />");

            var logger = ConsoleTestLogger.Create("Test");
            var settings = new AnalyzerSettings
            {
                NpmProjectPath = Path.Combine(npmDirectory, fileName)
            };

            var packages = new PackageInfoCollection(logger, settings);
            var strategy = new NpmProjectAnalysisStrategy(_ => new ProjectPolicy(), logger);

            // Act
            await strategy.ExecuteAnalysis(Path.Combine(solutionDirectory, "My.slnx"), settings, packages);

            // Assert
            settings.NpmPackageManager.Should().Be(NpmPackageManager.Yarn);
            packages.Should().Contain(p => p.Name == "debug" && p.Version == "2.6.9");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [TestMethod]
    public async Task Uses_the_package_manager_of_an_explicitly_specified_lock_file_even_if_another_lock_file_is_present()
    {
        // Arrange
        string directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);

        try
        {
            var source = ChainablePath.Current / "TestCases" / "YarnApp";
            File.Copy(source / "package.json", Path.Combine(directory, "package.json"));
            File.Copy(source / "yarn.lock", Path.Combine(directory, "yarn.lock"));
            File.WriteAllText(Path.Combine(directory, "package-lock.json"), "{}");

            var logger = ConsoleTestLogger.Create("Test");
            var settings = new AnalyzerSettings();
            var packages = new PackageInfoCollection(logger, settings);
            var strategy = new NpmProjectAnalysisStrategy(_ => new ProjectPolicy(), logger);

            // Act
            await strategy.ExecuteAnalysis(Path.Combine(directory, "yarn.lock"), settings, packages);

            // Assert
            settings.NpmPackageManager.Should().Be(NpmPackageManager.Yarn);
            packages.Should().Contain(p => p.Name == "debug" && p.Version == "2.6.9");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [TestMethod]
    public async Task Only_denies_install_scripts_of_packages_without_an_exception()
    {
        // Arrange
        string directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);

        try
        {
            await File.WriteAllTextAsync(Path.Combine(directory, "package.json"), "{}");
            await File.WriteAllTextAsync(Path.Combine(directory, "package-lock.json"),
                """
                {
                    "lockfileVersion": 3,
                    "packages": {
                        "node_modules/packageguard-reviewed-addon": {
                            "version": "1.0.0",
                            "resolved": "https://registry.npmjs.org/packageguard-reviewed-addon/-/packageguard-reviewed-addon-1.0.0.tgz",
                            "integrity": "sha512-reviewed",
                            "hasInstallScript": true
                        },
                        "node_modules/packageguard-unknown-addon": {
                            "version": "1.0.0",
                            "resolved": "https://registry.npmjs.org/packageguard-unknown-addon/-/packageguard-unknown-addon-1.0.0.tgz",
                            "integrity": "sha512-unknown",
                            "hasInstallScript": true
                        }
                    }
                }
                """);

            var logger = ConsoleTestLogger.Create("Test");
            var settings = new AnalyzerSettings();
            var packages = new PackageInfoCollection(logger, settings);
            var policy = new ProjectPolicy
            {
                DenyList = new DenyList { DenyInstallScripts = true },
                InstallScriptExceptions = { new InstallScriptException("packageguard-reviewed-addon", "1.0.0", "sha512-reviewed", null) }
            };

            var strategy = new NpmProjectAnalysisStrategy(_ => policy, logger);

            // Act
            PolicyViolation[] violations = await strategy.ExecuteAnalysis(directory, settings, packages);

            // Assert
            violations.Should().ContainSingle().Which.PackageId.Should().Be("packageguard-unknown-addon");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [TestMethod]
    public async Task Can_analyze_yarn_projects_without_lock_file()
    {
        // Arrange
        var project = ChainablePath.Current / "TestCases" / "YarnAppWithoutLockFile";
        project.GlobFiles("*lock.json", "node_modules\\**").DeleteFileOrDirectory();

        var analyzer = new ProjectAnalyzer(licenseFetcher)
        {
            Logger = ConsoleTestLogger.Create("Test")
        };

        // Act
        var violations = await analyzer.ExecuteAnalysis(project, new AnalyzerSettings
        {
            NpmPackageManager = NpmPackageManager.Yarn,
        }, _ => new ProjectPolicy
        {
            AllowList = new AllowList
            {
                Licenses = ["not-mit"]
            }
        });

        // Assert
        violations.Should().ContainEquivalentOf(new
        {
            FeedName = "npm",
            FeedUrl = "https://registry.yarnpkg.com/debug/-/debug-2.6.9.tgz#5d128515df134ff327e90a4c93f4e077a536341f",
            License = "MIT",
            PackageId = "debug",
            Version = "2.6.9"
        });
    }

    [TestMethod]
    public async Task Can_analyze_pnpm_projects()
    {
        // Arrange
        var project = ChainablePath.Current / "TestCases" / "PNpmApp";
        var analyzer = new ProjectAnalyzer(licenseFetcher)
        {
            Logger = ConsoleTestLogger.Create("Test")
        };

        // Act
        var violations = await analyzer.ExecuteAnalysis(project, new AnalyzerSettings
        {
            NpmPackageManager = NpmPackageManager.Pnpm,
            SkipRestore = true
        }, _ => new ProjectPolicy
        {
            AllowList = new AllowList
            {
                Licenses = ["not-mit"]
            }
        });

        // Assert
        violations.Should().ContainEquivalentOf(new
        {
            FeedName = "npm",
            FeedUrl = "https://registry.npmjs.org/content-type/-/content-type-1.0.5.tgz",
            License = "MIT",
            PackageId = "content-type",
            Version = "1.0.5"
        });
    }

    [TestMethod]
    public async Task Can_analyze_pnpm_projects_without_lock_file()
    {
        EnsureExecutableIsAvailable("pnpm");

        // Arrange
        var project = ChainablePath.Current / "TestCases" / "PnpmAppWithoutLockFile";
        project.GlobFiles("*lock.json", "node_modules\\**").DeleteFileOrDirectory();

        var analyzer = new ProjectAnalyzer(licenseFetcher)
        {
            Logger = ConsoleTestLogger.Create("Test")
        };

        // Act
        var violations = await analyzer.ExecuteAnalysis(project, new AnalyzerSettings
        {
            NpmPackageManager = NpmPackageManager.Pnpm,
        }, _ => new ProjectPolicy
        {
            AllowList = new AllowList
            {
                Licenses = ["not-mit"]
            }
        });

        // Assert
        violations.Should().ContainEquivalentOf(new
        {
            FeedName = "npm",
            FeedUrl = "https://registry.npmjs.org/content-type/-/content-type-1.0.5.tgz",
            License = "MIT",
            PackageId = "content-type",
            Version = "1.0.5"
        });
    }

    private static void EnsureExecutableIsAvailable(string executableName)
    {
        string[] fileNames = OperatingSystem.IsWindows()
            ? [$"{executableName}.exe", $"{executableName}.cmd", $"{executableName}.bat"]
            : [executableName];

        if (!TryFindExecutable(fileNames))
        {
            Assert.Inconclusive($"Skipping test because '{executableName}' is not available on PATH.");
        }
    }

    private static bool TryFindExecutable(string[] fileNames)
    {
        string path = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        return path
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Any(directory => fileNames.Any(fileName => File.Exists(Path.Combine(directory, fileName))));
    }

    [TestMethod]
    public async Task Can_disable_npm_scanning_entirely()
    {
        // Arrange
        var project = ChainablePath.Current / "TestCases" / "NpmApp";

        var analyzer = new ProjectAnalyzer(licenseFetcher)
        {
            Logger = ConsoleTestLogger.Create("Test")
        };

        // Act
        var violations = await analyzer.ExecuteAnalysis(project, new AnalyzerSettings
        {
            NpmPackageManager = NpmPackageManager.None,
        }, _ => new ProjectPolicy
        {
            AllowList = new AllowList
            {
                Licenses = ["not-mit"]
            },
        });

        // Assert
        violations.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Can_prevent_fetching_metadata_from_a_private_npm_feed()
    {
        // Arrange
        var testProject = ChainablePath.Current / "TestCases" / "NpmPrivateRegistryApp";
        var packageLockPath = testProject / "package-lock-private-registry.json";
        File.Copy(packageLockPath, testProject / "package-lock.json", true);

        var analyzer = new ProjectAnalyzer(licenseFetcher)
        {
            Logger = ConsoleTestLogger.Create("Test"),
        };

        // Act
        AnalyzerSettings settings = new()
        {
            SkipRestore = true,
        };

        var violations = await analyzer.ExecuteAnalysis(testProject, settings, _ => new ProjectPolicy
        {
            AllowList = new AllowList
            {
                Licenses = ["not-mit"]
            },
            IgnoredFeeds = new[]
            {
                "*npm.mycompany.com*"
            }
        });

        // Assert
        violations.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Marks_an_npm_package_with_a_denied_license_as_incompatible_with_the_policy()
    {
        // Arrange
        var project = ChainablePath.Current / "TestCases" / "NpmApp";

        var analyzer = new ProjectAnalyzer(licenseFetcher)
        {
            Logger = ConsoleTestLogger.Create("Test")
        };

        // Act
        AnalysisResult result = await analyzer.ExecuteAnalysisWithRisk(project, new AnalyzerSettings(), _ => new ProjectPolicy
        {
            DenyList = new DenyList
            {
                Licenses = ["MIT"]
            }
        });

        // Assert
        result.Packages.Single(p => p.Name == "cookie").IsLicensePolicyCompatible.Should().BeFalse();
    }

    [TestMethod]
    [TestCategory("Integration")]
    public async Task Adds_legal_risk_to_an_npm_package_with_a_license_that_is_incompatible_with_the_policy()
    {
        // Arrange
        var project = ChainablePath.Current / "TestCases" / "NpmApp";

        var analyzer = new ProjectAnalyzer(licenseFetcher)
        {
            Logger = ConsoleTestLogger.Create("Test")
        };

        var settings = new AnalyzerSettings
        {
            ReportRisk = true
        };

        // Act
        AnalysisResult allowedResult = await analyzer.ExecuteAnalysisWithRisk(project, settings, _ => new ProjectPolicy
        {
            AllowList = new AllowList
            {
                Licenses = ["MIT"]
            }
        }, SelectCookie);

        AnalysisResult deniedResult = await analyzer.ExecuteAnalysisWithRisk(project, settings, _ => new ProjectPolicy
        {
            DenyList = new DenyList
            {
                Licenses = ["MIT"]
            }
        }, SelectCookie);

        // Assert
        PackageInfo allowedCookie = allowedResult.Packages.Single(p => p.Name == "cookie");
        PackageInfo deniedCookie = deniedResult.Packages.Single(p => p.Name == "cookie");

        deniedCookie.RiskDimensions.LegalRisk.Should().BeGreaterThan(allowedCookie.RiskDimensions.LegalRisk);
        deniedCookie.RiskDimensions.LegalRiskRationale.Should()
            .Contain("License is incompatible with configured policy (+3.0)");
    }

    private static PackageInfo[] SelectCookie(PackageInfo[] packages) => packages.Where(p => p.Name == "cookie").ToArray();
}
