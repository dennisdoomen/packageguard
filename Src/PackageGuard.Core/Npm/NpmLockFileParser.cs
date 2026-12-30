using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using PackageGuard.Core.Package;
using Pathy;

namespace PackageGuard.Core.Npm;

/// <summary>
/// Loads and parses npm package-lock.json files to extract package information.
/// </summary>
internal class NpmLockFileParser
{
    /// <summary>
    /// The fetcher used to retrieve additional metadata from the NPM registry.
    /// </summary>
    private readonly NpmRegistryMetadataFetcher metadataFetcher;

    /// <summary>
    /// The logger used to record diagnostic and informational messages.
    /// </summary>
    private readonly ILogger logger;

    /// <summary>
    /// Initializes a new instance of <see cref="NpmLockFileParser"/> with the specified metadata fetcher and optional logger.
    /// </summary>
    /// <param name="metadataFetcher">The fetcher used to retrieve additional package metadata from the NPM registry.</param>
    /// <param name="logger">An optional logger; defaults to <see cref="NullLogger.Instance"/> when not provided.</param>
    public NpmLockFileParser(NpmRegistryMetadataFetcher metadataFetcher, ILogger? logger = null)
    {
        this.metadataFetcher = metadataFetcher;
        this.logger = logger ?? NullLogger.Instance;
    }

    /// <summary>
    /// Parses an npm package-lock.json file and populates a <see cref="PackageInfoCollection"/> with the packages found.
    /// </summary>
    /// <param name="lockFilePath">The full path to the package-lock.json file.</param>
    /// <param name="packages">The collection to populate with package information.</param>
    public async Task CollectPackageMetadata(ChainablePath lockFilePath, PackageInfoCollection packages)
    {
        NpmPackageLock? lockFile = LoadPackageLockFile(lockFilePath);

        if (lockFile is null || lockFile.Packages.Count == 0)
        {
            return;
        }

        foreach (var (packagePath, packageEntry) in lockFile.Packages)
        {
            // Skip the root package entry (empty string key)
            if (string.IsNullOrEmpty(packagePath))
            {
                continue;
            }

            // Extract package name from the path (e.g., "node_modules/express" -> "express")
            string packageName = packagePath.StartsWith("node_modules/")
                ? packagePath.Substring("node_modules/".Length)
                : packagePath;

            // Handle scoped packages (e.g., "@types/node")
            if (packageName.Contains("/") && packageName.StartsWith("@"))
            {
                // For scoped packages, keep the full name including scope
                // Already in correct format
            }
            else if (packageName.Contains("/"))
            {
                // For nested dependencies like "node_modules/express/node_modules/accepts",
                // extract the last part
                var parts = packageName.Split('/');
                int nodeModulesIndex = Array.LastIndexOf(parts, "node_modules");
                if (nodeModulesIndex >= 0 && nodeModulesIndex < parts.Length - 1)
                {
                    packageName = parts[nodeModulesIndex + 1];
                }
            }

            if (string.IsNullOrWhiteSpace(packageEntry.Version))
            {
                logger.LogDebug("Skipping package {Name} with no version", packageName);
                continue;
            }

            var packageInfo = new PackageInfo
            {
                Name = packageName,
                Version = packageEntry.Version,
                License = packageEntry.License,
                LicenseEvidence = packageEntry.License is not null ? LicenseEvidence.Declared : LicenseEvidence.Unknown,
                Source = "npm",
                SourceUrl = packageEntry.Resolved ?? "https://registry.npmjs.org",
                IntegrityHash = packageEntry.IntegrityHash,
                ArtifactUrl = packageEntry.Resolved,
                HasInstallScripts = packageEntry.HasInstallScript,
                DependencyDepth = Math.Max(1, packagePath.Split("node_modules/", StringSplitOptions.RemoveEmptyEntries).Length)
            };

            packageInfo = packages.Add(packageInfo);
            packageInfo.TrackAsUsedInProject(lockFilePath.Directory);

            // Fetch scripts for positive lockfile markers and resolve unknown (absent marker) script status.
            // A package without a cache time stamp is new or has expired, so its metadata may be outdated.
            if (packageInfo.CacheUpdatedAt is null || packageInfo.HasInstallScripts != false ||
                packageInfo.License is null || packageInfo.RepositoryUrl is null || packageInfo.LicenseUrl is null)
            {
                await metadataFetcher.FetchMetadataAsync(packageInfo);
            }

            logger.LogDebug("Added npm package {Name} {Version} with license {License}",
                packageName, packageEntry.Version, packageInfo.License ?? "Unknown");
        }
    }

    /// <summary>
    /// Loads and parses a package-lock.json file from the specified path.
    /// </summary>
    /// <param name="packageLockPath">The full path to the package-lock.json file.</param>
    /// <returns>An <see cref="NpmPackageLock"/> object containing the parsed data, or null if parsing fails.</returns>
    private NpmPackageLock? LoadPackageLockFile(string packageLockPath)
    {
        if (!File.Exists(packageLockPath))
        {
            logger.LogWarning("Package-lock.json file not found at {Path}", packageLockPath);
            return null;
        }

        try
        {
            logger.LogInformation("Loading npm lock file from {Path}", packageLockPath);

            string jsonContent = File.ReadAllText(packageLockPath);
            var options = new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true,
                AllowTrailingCommas = true
            };

            NpmPackageLock? lockFile = JsonSerializer.Deserialize<NpmPackageLock>(jsonContent, options);
            if (lockFile == null)
            {
                logger.LogWarning("Failed to deserialize package-lock.json from {Path}", packageLockPath);
                return null;
            }

            logger.LogInformation("Successfully loaded npm lock file with {PackageCount} packages",
                lockFile.Packages.Count);

            return lockFile;
        }
        catch (JsonException ex)
        {
            logger.LogError(ex, "Failed to parse package-lock.json from {Path}", packageLockPath);
            return null;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Unexpected error while loading package-lock.json from {Path}", packageLockPath);
            return null;
        }
    }
}
