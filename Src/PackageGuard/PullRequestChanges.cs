using System.ComponentModel;
using CliWrap;
using CliWrap.Buffered;
using Microsoft.Extensions.Logging;

namespace PackageGuard;

/// <summary>
/// Determines whether the changes of a pull request can affect the outcome of a scan, by comparing the working directory
/// with the branch the pull request targets.
/// </summary>
internal sealed class PullRequestChanges(ILogger logger, string workingDirectory)
{
    /// <summary>
    /// The extensions of the files that decide which NuGet packages a project uses.
    /// </summary>
    private static readonly string[] RelevantExtensions = [".csproj", ".props", ".targets", ".sln", ".slnx"];

    /// <summary>
    /// The files that decide which packages are used and where they come from, and the policy they are checked against.
    /// </summary>
    private static readonly string[] RelevantFileNames =
    [
        "packages.lock.json", "nuget.config", "global.json",
        "package.json", "package-lock.json", "yarn.lock", "pnpm-lock.yaml", "pnpm-workspace.yaml",
        ".npmrc", ".yarnrc", ".yarnrc.yml",
        "packageguard.config.json"
    ];

    /// <summary>
    /// Returns the target branch that the CI system reports for the current pull request, or <c>null</c> when it reports none.
    /// </summary>
    public static string? FindBaseFromEnvironment()
    {
        string? branch = Environment.GetEnvironmentVariable("GITHUB_BASE_REF");
        if (string.IsNullOrWhiteSpace(branch))
        {
            branch = Environment.GetEnvironmentVariable("SYSTEM_PULLREQUEST_TARGETBRANCH");
        }

        if (string.IsNullOrWhiteSpace(branch))
        {
            return null;
        }

        const string prefix = "refs/heads/";
        return "origin/" + (branch.StartsWith(prefix, StringComparison.Ordinal) ? branch[prefix.Length..] : branch);
    }

    /// <summary>
    /// Returns <c>false</c> only when it is certain that no file changed since <paramref name="baseReference"/> that affects
    /// the packages or the policy. When the changes cannot be determined, the scan is needed.
    /// </summary>
    /// <param name="baseReference">The branch or commit to compare with, if known.</param>
    /// <param name="configPath">The explicitly specified policy file, which can have any name.</param>
    public async Task<bool> RequireScanAsync(string? baseReference, string? configPath)
    {
        if (string.IsNullOrWhiteSpace(baseReference))
        {
            logger.LogInformation("The target branch of the pull request is unknown, so running the scan. Use --pr-base to specify it");
            return true;
        }

        string[]? changedFiles = await FindChangedFilesAsync(baseReference);
        if (changedFiles is null)
        {
            return true;
        }

        string? relevantFile = changedFiles.FirstOrDefault(file => IsRelevant(file, configPath));
        if (relevantFile is not null)
        {
            logger.LogInformation("{File} changed since {Base}, so running the scan", relevantFile, baseReference);
        }

        return relevantFile is not null;
    }

    /// <summary>
    /// Returns the files that differ from the point where the pull request branched off, including changes that are not
    /// committed yet, or <c>null</c> when Git cannot tell.
    /// </summary>
    private async Task<string[]?> FindChangedFilesAsync(string baseReference)
    {
        try
        {
            string root = (await RunGitAsync(workingDirectory, "rev-parse", "--show-toplevel")).Trim();
            string mergeBase = (await RunGitAsync(root, "merge-base", baseReference, "HEAD")).Trim();

            // Without --no-renames, Git only reports the new name of a renamed file
            string tracked = await RunGitAsync(root, "diff", "--name-only", "--no-renames", "-z", mergeBase, "--");
            string untracked = await RunGitAsync(root, "ls-files", "--others", "--exclude-standard", "-z");

            return (tracked + untracked).Split('\0', StringSplitOptions.RemoveEmptyEntries);
        }
        catch (Exception ex) when (ex is CliWrap.Exceptions.CommandExecutionException or Win32Exception)
        {
            logger.LogWarning(
                "Could not determine what changed since {Base}, so running the scan. Make sure that Git is installed and " +
                "that the full history is checked out", baseReference);

            logger.LogDebug(ex, "Git failed");
            return null;
        }
    }

    private static async Task<string> RunGitAsync(string directory, params string[] arguments)
    {
        BufferedCommandResult result = await Cli.Wrap("git")
            .WithWorkingDirectory(directory)
            .WithArguments(arguments)
            .ExecuteBufferedAsync();

        return result.StandardOutput;
    }

    private static bool IsRelevant(string file, string? configPath)
    {
        string name = Path.GetFileName(file);

        return RelevantExtensions.Contains(Path.GetExtension(name), StringComparer.OrdinalIgnoreCase) ||
               RelevantFileNames.Contains(name, StringComparer.OrdinalIgnoreCase) ||
               $"/{file}".EndsWith("/.packageguard/config.json", StringComparison.OrdinalIgnoreCase) ||
               (configPath is not null && name.Equals(Path.GetFileName(configPath), StringComparison.OrdinalIgnoreCase));
    }
}
