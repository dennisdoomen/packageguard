using System.IO.Compression;
using MemoryPack;
using Microsoft.Extensions.Logging;
using Pathy;

namespace PackageGuard.Core.GitHub;

/// <summary>
/// Stores GitHub API responses together with their entity tags so that later runs can revalidate them with a
/// conditional request. GitHub does not charge a <c>304 Not Modified</c> against the primary rate limit of an
/// authenticated caller, which makes repeated runs far cheaper.
/// </summary>
internal sealed class GitHubResponseCache(ILogger logger)
{
    /// <summary>
    /// Cached responses keyed by request URL.
    /// </summary>
    private readonly Dictionary<string, GitHubResponseCacheEntry> entries = new(StringComparer.Ordinal);

    /// <summary>
    /// Guards concurrent access to <see cref="entries"/>.
    /// </summary>
    private readonly Lock entriesLock = new();

    /// <summary>
    /// Responses larger than this are not persisted, keeping the cache file to a sensible size.
    /// </summary>
    private const int MaxCacheableBodyLength = 512 * 1024;

    /// <summary>
    /// How long a "resource does not exist" answer is trusted before it is probed again.
    /// </summary>
    private static readonly TimeSpan NotFoundLifetime = TimeSpan.FromDays(7);

    /// <summary>
    /// How long a response that no run asks for is kept.
    /// </summary>
    private static readonly TimeSpan UnusedLifetime = TimeSpan.FromDays(30);

    /// <summary>
    /// Returns the cached entry for <paramref name="url"/>, or <see langword="null"/> when nothing is cached.
    /// </summary>
    public GitHubResponseCacheEntry? Find(string url)
    {
        lock (entriesLock)
        {
            if (!entries.TryGetValue(url, out GitHubResponseCacheEntry? entry))
            {
                return null;
            }

            entry.IsUsed = true;
            return entry;
        }
    }

    /// <summary>
    /// Returns <see langword="true"/> when a recent request established that <paramref name="url"/> does not exist.
    /// </summary>
    public bool IsKnownToBeMissing(string url)
    {
        GitHubResponseCacheEntry? entry = Find(url);
        return entry is { IsNotFound: true } && DateTimeOffset.UtcNow - entry.StoredAt <= NotFoundLifetime;
    }

    /// <summary>
    /// Returns the cached response for <paramref name="url"/> when its body was trimmed to <paramref name="fields"/>,
    /// or <see langword="null"/> when nothing usable is cached. A body trimmed to another selection can lack a
    /// property the caller reads, so it is fetched again instead of revalidated.
    /// </summary>
    public GitHubResponseCacheEntry? FindResponse(string url, GitHubResponseFields fields)
    {
        GitHubResponseCacheEntry? entry = Find(url);
        return entry is { IsNotFound: false } && entry.Fields == fields.Signature ? entry : null;
    }

    /// <summary>
    /// Returns the body of a response the API already confirmed during this run, or <see langword="null"/> when the
    /// URL has not been requested yet. Several components ask for the same repository, and GitHub data does not
    /// change over the course of a single run.
    /// </summary>
    public string? FindFreshBody(string url, GitHubResponseFields fields)
    {
        GitHubResponseCacheEntry? entry = FindResponse(url, fields);
        return entry is { IsFreshThisRun: true } ? entry.Body : null;
    }

    /// <summary>
    /// Stores a successful response body, already trimmed to <paramref name="fields"/>, and its entity tag.
    /// </summary>
    public void StoreResponse(string url, string? eTag, string body, GitHubResponseFields fields)
    {
        if (body.Length > MaxCacheableBodyLength)
        {
            Remove(url);
            return;
        }

        Store(url, entry =>
        {
            entry.ETag = eTag;
            entry.Body = body;
            entry.Fields = fields.Signature;
            entry.IsNotFound = false;
        });
    }

    /// <summary>
    /// Records that <paramref name="url"/> does not exist, so the same probe is not repeated on every run.
    /// </summary>
    public void StoreNotFound(string url) => Store(url, entry =>
    {
        entry.ETag = null;
        entry.Body = string.Empty;
        entry.Fields = null;
        entry.IsNotFound = true;
    });

    /// <summary>
    /// Marks an entry the API confirmed as unchanged as fresh for the remainder of this run, without touching its
    /// stored timestamp, so a run in which nothing actually changed does not rewrite the persisted cache file.
    /// </summary>
    public void MarkAsRevalidated(string url)
    {
        lock (entriesLock)
        {
            if (entries.TryGetValue(url, out GitHubResponseCacheEntry? entry))
            {
                entry.IsUsed = true;
                entry.IsFreshThisRun = true;
            }
        }
    }

    /// <summary>
    /// Loads previously persisted responses from <paramref name="cacheFilePath"/>, ignoring a missing or unreadable file.
    /// </summary>
    public async Task LoadAsync(string cacheFilePath)
    {
        if (!File.Exists(cacheFilePath))
        {
            return;
        }

        try
        {
            GitHubResponseCacheEntry[] loaded = await ReadEntriesAsync(cacheFilePath);
            lock (entriesLock)
            {
                foreach (GitHubResponseCacheEntry entry in loaded)
                {
                    entries[entry.Url] = entry;
                }
            }

            logger.LogDebug("Loaded {Count} cached GitHub responses from {CacheFilePath}", loaded.Length, cacheFilePath);
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Could not load the GitHub response cache from {CacheFilePath}", cacheFilePath);
        }
    }

    /// <summary>
    /// Persists every entry that was used during this run or stored recently to <paramref name="cacheFilePath"/>.
    /// </summary>
    /// <remarks>
    /// A run in which every risk profile is still fresh asks GitHub for nothing. Keeping only what such a run used would
    /// drop the entity tags that the next refresh needs to revalidate the responses.
    /// </remarks>
    public async Task SaveAsync(string cacheFilePath)
    {
        GitHubResponseCacheEntry[] used;
        lock (entriesLock)
        {
            used = entries.Values
                .Where(entry => entry.IsUsed || DateTimeOffset.UtcNow - entry.StoredAt <= UnusedLifetime)
                .ToArray();
        }

        try
        {
            cacheFilePath.ToPath().Directory.CreateDirectoryRecursively();
            await WriteEntriesAsync(cacheFilePath, used);
            logger.LogDebug("Persisted {Count} cached GitHub responses to {CacheFilePath}", used.Length, cacheFilePath);
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Could not persist the GitHub response cache to {CacheFilePath}", cacheFilePath);
        }
    }

    /// <summary>
    /// Reads and decompresses the persisted entries.
    /// </summary>
    private static async Task<GitHubResponseCacheEntry[]> ReadEntriesAsync(string cacheFilePath)
    {
        await using FileStream fileStream = new(cacheFilePath, FileMode.Open, FileAccess.Read);
        await using BrotliStream decompressor = new(fileStream, CompressionMode.Decompress);
        return await MemoryPackSerializer.DeserializeAsync<GitHubResponseCacheEntry[]>(decompressor) ?? [];
    }

    /// <summary>
    /// Compresses and writes the given entries.
    /// </summary>
    private static async Task WriteEntriesAsync(string cacheFilePath, GitHubResponseCacheEntry[] used)
    {
        await using FileStream fileStream = new(cacheFilePath, FileMode.Create, FileAccess.Write);
        await using BrotliStream compressor = new(fileStream, CompressionLevel.Fastest);
        await MemoryPackSerializer.SerializeAsync(compressor, used);
    }

    /// <summary>
    /// Applies <paramref name="update"/> to the entry for <paramref name="url"/>, creating it when needed, and stamps
    /// it as freshly revalidated.
    /// </summary>
    private void Store(string url, Action<GitHubResponseCacheEntry> update)
    {
        lock (entriesLock)
        {
            if (!entries.TryGetValue(url, out GitHubResponseCacheEntry? entry))
            {
                entry = new GitHubResponseCacheEntry { Url = url };
                entries[url] = entry;
            }

            update(entry);
            entry.StoredAt = DateTimeOffset.UtcNow;
            entry.IsUsed = true;
            entry.IsFreshThisRun = true;
        }
    }

    /// <summary>
    /// Drops the entry for <paramref name="url"/>, if any.
    /// </summary>
    private void Remove(string url)
    {
        lock (entriesLock)
        {
            entries.Remove(url);
        }
    }
}
