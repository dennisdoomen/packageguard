using MemoryPack;

namespace PackageGuard.Core.GitHub;

/// <summary>
/// A single cached GitHub API response, used to revalidate the resource with a conditional request instead of
/// downloading it again.
/// </summary>
[MemoryPackable]
internal sealed partial class GitHubResponseCacheEntry
{
    /// <summary>
    /// The absolute request URL this entry was stored for.
    /// </summary>
    public required string Url { get; init; }

    /// <summary>
    /// The entity tag returned with the response, replayed as <c>If-None-Match</c> on the next request.
    /// </summary>
    public string? ETag { get; set; }

    /// <summary>
    /// The response body, or an empty string when the response carried no content.
    /// </summary>
    public string Body { get; set; } = string.Empty;

    /// <summary>
    /// Indicates that the resource did not exist when it was last requested.
    /// </summary>
    public bool IsNotFound { get; set; }

    /// <summary>
    /// The moment the entry's body was last fetched or confirmed missing. A later run that revalidates this entry
    /// and finds it unchanged only updates this timestamp when it is more than a week old.
    /// </summary>
    [MemoryPackIgnore]
    public DateTimeOffset StoredAt { get; set; }

    [MemoryPackInclude]
    private Net10DateTimeOffset SerializedStoredAt
    {
        get => StoredAt;
        set => StoredAt = value;
    }

    /// <summary>
    /// The <see cref="GitHubResponseFields.Signature"/> of the selection <see cref="Body"/> was trimmed to, or
    /// <see langword="null"/> for an entry without a body or one written before responses were trimmed.
    /// </summary>
    /// <remarks>
    /// Declared after the other persisted members, which MemoryPack requires to keep reading older cache files.
    /// </remarks>
    public string? Fields { get; set; }

    /// <summary>
    /// Indicates whether the entry was read or written during the current run. Old entries that were
    /// left untouched are dropped when the cache is persisted, so the file does not grow without bound.
    /// </summary>
    [MemoryPackIgnore]
    public bool IsUsed { get; set; }

    /// <summary>
    /// Indicates that the API confirmed this body during the current run, which means it can be handed to further
    /// callers without asking GitHub again.
    /// </summary>
    [MemoryPackIgnore]
    public bool IsFreshThisRun { get; set; }
}
