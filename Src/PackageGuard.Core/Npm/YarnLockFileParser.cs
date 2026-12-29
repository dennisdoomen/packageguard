using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using PackageGuard.Core.Package;
using Pathy;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace PackageGuard.Core.Npm;

/// <summary>
/// Loads and parses Yarn yarn.lock files (both v1 and v2 formats) to extract package information.
/// </summary>
internal class YarnLockFileParser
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
    /// Initializes a new instance of <see cref="YarnLockFileParser"/> with the specified metadata fetcher and optional logger.
    /// </summary>
    /// <param name="metadataFetcher">The fetcher used to retrieve additional package metadata from the NPM registry.</param>
    /// <param name="logger">An optional logger; defaults to <see cref="NullLogger.Instance"/> when not provided.</param>
    public YarnLockFileParser(NpmRegistryMetadataFetcher metadataFetcher, ILogger? logger = null)
    {
        this.metadataFetcher = metadataFetcher;
        this.logger = logger ?? NullLogger.Instance;
    }

    /// <summary>
    /// Parses a Yarn yarn.lock file and populates a <see cref="PackageInfoCollection"/> with the packages found.
    /// Supports both Yarn v1 (custom text format) and Yarn v2+ (YAML format).
    /// </summary>
    /// <param name="yarnLockPath">The full path to the yarn.lock file.</param>
    /// <param name="packages">The collection to populate with package information.</param>
    public async Task CollectPackageMetadata(ChainablePath yarnLockPath, PackageInfoCollection packages)
    {
        if (!File.Exists(yarnLockPath))
        {
            logger.LogWarning("yarn.lock file not found at {Path}", yarnLockPath);
            return;
        }

        try
        {
            logger.LogInformation("Loading Yarn lock file from {Path}", yarnLockPath);

            string content = File.ReadAllText(yarnLockPath);

            // Detect Yarn version based on format
            bool isYarnV2 = IsYarnV2Format(content);

            IReadOnlyList<YarnPackageData> parsedPackages;
            if (isYarnV2)
            {
                logger.LogDebug("Detected Yarn v2+ format (YAML)");
                parsedPackages = ParseYarnV2Lock(content);
            }
            else
            {
                logger.LogDebug("Detected Yarn v1 format");
                parsedPackages = ParseYarnV1Lock(content);
            }

            logger.LogInformation("Successfully parsed yarn.lock with {PackageCount} packages", parsedPackages.Count);

            foreach (YarnPackageData packageData in parsedPackages)
            {
                var packageInfo = new PackageInfo
                {
                    Name = packageData.Name,
                    Version = packageData.Version,
                    License = null, // Yarn lock files typically don't include license info
                    Source = "npm",
                    SourceUrl = packageData.SourceUrl ?? "https://registry.npmjs.org",
                    IntegrityHash = packageData.IntegrityHash,
                    ArtifactUrl = packageData.ArtifactUrl,
                    DependencyDepth = 1
                };

                packageInfo = packages.Add(packageInfo);
                packageInfo.TrackAsUsedInProject(yarnLockPath.Directory);

                // Fetch additional metadata from NPM registry since Yarn lock doesn't include license
                await metadataFetcher.FetchMetadataAsync(packageInfo);

                logger.LogDebug("Added Yarn package {Name} {Version} with license {License}",
                    packageData.Name, packageData.Version, packageInfo.License ?? "Unknown");
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to parse yarn.lock from {Path}", yarnLockPath);
        }
    }

    /// <summary>
    /// Detects if the yarn.lock file is in Yarn v2+ format (YAML with __metadata).
    /// </summary>
    private bool IsYarnV2Format(string content)
    {
        // Yarn v2+ files have a __metadata section at the top
        return content.Contains("__metadata:");
    }

    /// <summary>
    /// Parses the Yarn v2+ YAML lock file format into a list with every version of every package.
    /// </summary>
    private IReadOnlyList<YarnPackageData> ParseYarnV2Lock(string content)
    {
        var packages = new List<YarnPackageData>();

        try
        {
            var deserializer = new DeserializerBuilder()
                .WithNamingConvention(CamelCaseNamingConvention.Instance)
                .IgnoreUnmatchedProperties()
                .Build();

            var lockFile = deserializer.Deserialize<Dictionary<string, object>>(content);

            foreach (var (key, value) in lockFile)
            {
                // Skip metadata and other special entries
                if (key.StartsWith("__") || value is not Dictionary<object, object> packageData)
                {
                    continue;
                }

                // Prefer the resolution (e.g. "express@npm:4.18.2"), because the key of an aliased package starts with
                // the alias instead of the real package name.
                string? resolution = packageData.TryGetValue("resolution", out object? resolutionObj)
                    ? resolutionObj?.ToString()
                    : null;

                string packageName = ParseYarnV2PackageKey(resolution ?? key);

                if (string.IsNullOrEmpty(packageName))
                {
                    continue;
                }

                string? version = null;

                if (packageData.TryGetValue("version", out object? versionObj))
                {
                    version = versionObj.ToString();
                }

                // Extract version from resolution if not present
                // Format: "package@npm:version"
                if (version == null && resolution != null)
                {
                    var resMatch = Regex.Match(resolution, @"@npm:(.+)$");
                    if (resMatch.Success)
                    {
                        version = resMatch.Groups[1].Value;
                    }
                }

                if (!string.IsNullOrEmpty(version))
                {
                    // For Yarn v2, construct resolved URL from npm registry
                    string resolvedUrl =
                        $"https://registry.yarnpkg.com/{packageName}/-/{packageName.Split('/').Last()}-{version}.tgz";

                    packages.Add(new YarnPackageData
                    {
                        Name = packageName,
                        Version = version,
                        SourceUrl = resolvedUrl,
                        IntegrityHash = packageData.TryGetValue("checksum", out object? checksum)
                            ? checksum.ToString()
                            : null
                    });
                }
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to parse Yarn v2 lock file");
        }

        return packages;
    }

    /// <summary>
    /// Parses a Yarn v2 package key to extract the package name.
    /// Format: "package@npm:^version" or "@scope/package@npm:^version"
    /// </summary>
    private string ParseYarnV2PackageKey(string key)
    {
        // Remove quotes if present
        key = key.Trim('"', '\'');

        // Handle scoped packages: @scope/package@npm:^version
        if (key.StartsWith("@"))
        {
            // Find the second @ which separates name from descriptor
            int secondAtIndex = key.IndexOf('@', 1);
            if (secondAtIndex > 0)
            {
                string packageName = key.Substring(0, secondAtIndex);
                return packageName;
            }
        }
        else
        {
            // Regular package: package@npm:^version
            int atIndex = key.IndexOf('@');
            if (atIndex > 0)
            {
                string packageName = key.Substring(0, atIndex);
                return packageName;
            }
        }

        return string.Empty;
    }

    /// <summary>
    /// Parses the Yarn v1 custom text lock file format into a list with every version of every package.
    /// </summary>
    private IReadOnlyList<YarnPackageData> ParseYarnV1Lock(string content)
    {
        var packages = new List<YarnPackageData>();
        var lines = content.Split('\n');

        string? currentPackageName = null;
        string currentVersion = "";
        string? currentResolved = null;
        string? currentIntegrityHash = null;
        int currentIndent = 0;

        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i];

            // Skip empty lines and comments
            if (string.IsNullOrWhiteSpace(line) || line.TrimStart().StartsWith("#"))
            {
                continue;
            }

            // Calculate indentation level
            int indent = line.Length - line.TrimStart().Length;

            // Package declaration (starts with quote or at indent 0)
            if (indent == 0 && (line.StartsWith("\"") || line.StartsWith("'") || !line.StartsWith(" ")))
            {
                // Save previous package if exists
                if (currentPackageName != null)
                {
                    packages.Add(new YarnPackageData
                    {
                        Name = currentPackageName,
                        Version = currentVersion,
                        SourceUrl = currentResolved,
                        ArtifactUrl = currentResolved,
                        IntegrityHash = currentIntegrityHash
                    });
                }

                // Parse package name from declaration like: "@babel/core@^7.0.0", @babel/core@^7.0.0:
                string packageDeclaration = line.TrimEnd(':');
                // Remove quotes if present
                packageDeclaration = packageDeclaration.Trim('"', '\'');

                // Remove the alias from an aliased package: alias@npm:package@version
                packageDeclaration = Regex.Replace(packageDeclaration,
                    @"^(?:@[^/]+/)?[^@]+@npm:(?=(?:@[^/@\s]+/)?[^@/,\s""]+@)", "");

                // Extract actual package name (before @ version specifier)
                // Handle scoped packages like @babel/core@^7.0.0
                string packageName;
                if (packageDeclaration.StartsWith("@"))
                {
                    // Scoped package: @scope/package@version
                    var match = Regex.Match(packageDeclaration, @"^(@[^/]+/[^@]+)@");
                    packageName = match.Success
                        ? match.Groups[1].Value
                        : packageDeclaration.Split('@')[0] + "/" + packageDeclaration.Split('@')[1];
                }
                else
                {
                    // Regular package: package@version
                    packageName = packageDeclaration.Split('@')[0];
                }

                currentPackageName = packageName;
                currentVersion = "";
                currentResolved = null;
                currentIntegrityHash = null;
                currentIndent = indent;
            }
            else if (currentPackageName != null && indent > currentIndent)
            {
                // Property of current package
                string trimmedLine = line.Trim();

                if (trimmedLine.StartsWith("version "))
                {
                    currentVersion = ExtractValue(trimmedLine, "version");
                }
                else if (trimmedLine.StartsWith("resolved "))
                {
                    currentResolved = ExtractValue(trimmedLine, "resolved");
                }
                else if (trimmedLine.StartsWith("integrity "))
                {
                    currentIntegrityHash = ExtractValue(trimmedLine, "integrity");
                }
            }
        }

        // Save last package
        if (currentPackageName != null)
        {
            packages.Add(new YarnPackageData
            {
                Name = currentPackageName,
                Version = currentVersion,
                SourceUrl = currentResolved,
                ArtifactUrl = currentResolved,
                IntegrityHash = currentIntegrityHash
            });
        }

        return packages;
    }

    /// <summary>
    /// Extracts the value portion of a Yarn v1 property line by removing the prefix and stripping surrounding quotes.
    /// </summary>
    /// <param name="line">The trimmed property line (e.g., <c>version "1.0.0"</c>).</param>
    /// <param name="prefix">The property name prefix to strip (e.g., <c>version </c>).</param>
    /// <returns>The unquoted value string.</returns>
    private string ExtractValue(string line, string prefix)
    {
        string value = line.Substring(prefix.Length).Trim();
        // Remove quotes
        value = value.Trim('"', '\'');
        return value;
    }

    /// <summary>
    /// Holds the name, resolved version and download URL for a package entry parsed from a yarn.lock file.
    /// </summary>
    private class YarnPackageData
    {
        /// <summary>
        /// Gets the name of the package. A lock file can contain multiple versions of it, so it is not unique.
        /// </summary>
        public required string Name { get; init; }

        /// <summary>
        /// Gets or sets the resolved version of the package.
        /// </summary>
        public string Version { get; init; } = "";

        /// <summary>
        /// Gets the URL that identifies the registry of the package. Yarn v2 does not record a URL, so for that format
        /// it is constructed from the package name and version.
        /// </summary>
        public string? SourceUrl { get; init; }

        /// <summary>
        /// Gets the tarball URL exactly as the lockfile recorded it, or <c>null</c> when the lockfile does not have one.
        /// </summary>
        public string? ArtifactUrl { get; init; }

        /// <summary>
        /// Gets the hash that Yarn recorded to verify the contents of the package artifact.
        /// </summary>
        public string? IntegrityHash { get; init; }
    }
}
