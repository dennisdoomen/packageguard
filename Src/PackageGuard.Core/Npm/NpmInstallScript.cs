using MemoryPack;

namespace PackageGuard.Core.Npm;

/// <summary>
/// Describes an npm lifecycle script that runs while installing a package.
/// </summary>
/// <param name="Name">The lifecycle script name.</param>
/// <param name="Command">The command executed by the lifecycle script.</param>
[MemoryPackable]
internal sealed partial record NpmInstallScript(string Name, string Command);
