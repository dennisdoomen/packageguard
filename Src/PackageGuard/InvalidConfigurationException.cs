namespace PackageGuard;

/// <summary>
/// Thrown when a configuration file contains a setting that PackageGuard cannot use.
/// </summary>
/// <param name="message">Explains which setting is invalid and what it needs.</param>
public sealed class InvalidConfigurationException(string message) : Exception(message);
