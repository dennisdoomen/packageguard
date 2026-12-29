using System;
using System.IO;
using System.IO.Compression;
using System.Threading.Tasks;
using FluentAssertions;
using MemoryPack;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PackageGuard.Core.GitHub;
using Pathy;

namespace PackageGuard.Specs.GitHub;

[TestClass]
public class GitHubResponseCacheSpecs
{
    private const string Url = "https://api.github.com/repos/some/repository";

    private readonly string cacheFilePath = ChainablePath.Temp / $"packageguard-{Guid.NewGuid():N}" / "github-responses.bin";

    [TestMethod]
    public async Task A_recent_response_survives_a_run_that_does_not_need_it()
    {
        // Arrange
        await PersistResponseStoredAt(DateTimeOffset.UtcNow.AddDays(-2));

        var unrelatedRun = new GitHubResponseCache(NullLogger.Instance);
        await unrelatedRun.LoadAsync(cacheFilePath);

        // Act
        await unrelatedRun.SaveAsync(cacheFilePath);

        // Assert
        var laterRun = new GitHubResponseCache(NullLogger.Instance);
        await laterRun.LoadAsync(cacheFilePath);
        laterRun.Find(Url).Should().BeEquivalentTo(new { ETag = "\"some-tag\"" });
    }

    [TestMethod]
    public async Task An_old_response_that_is_no_longer_needed_is_dropped()
    {
        // Arrange
        await PersistResponseStoredAt(DateTimeOffset.UtcNow.AddDays(-31));

        var unrelatedRun = new GitHubResponseCache(NullLogger.Instance);
        await unrelatedRun.LoadAsync(cacheFilePath);

        // Act
        await unrelatedRun.SaveAsync(cacheFilePath);

        // Assert
        var laterRun = new GitHubResponseCache(NullLogger.Instance);
        await laterRun.LoadAsync(cacheFilePath);
        laterRun.Find(Url).Should().BeNull();
    }

    [TestMethod]
    public async Task An_old_response_that_was_recently_confirmed_survives_a_run_that_does_not_need_it()
    {
        // Arrange
        await PersistResponseStoredAt(DateTimeOffset.UtcNow.AddDays(-31));

        var confirmingRun = new GitHubResponseCache(NullLogger.Instance);
        await confirmingRun.LoadAsync(cacheFilePath);
        confirmingRun.MarkAsRevalidated(Url);
        await confirmingRun.SaveAsync(cacheFilePath);

        var unrelatedRun = new GitHubResponseCache(NullLogger.Instance);
        await unrelatedRun.LoadAsync(cacheFilePath);

        // Act
        await unrelatedRun.SaveAsync(cacheFilePath);

        // Assert
        var laterRun = new GitHubResponseCache(NullLogger.Instance);
        await laterRun.LoadAsync(cacheFilePath);
        laterRun.Find(Url).Should().BeEquivalentTo(new { ETag = "\"some-tag\"" });
    }

    private async Task PersistResponseStoredAt(DateTimeOffset storedAt)
    {
        GitHubResponseCacheEntry[] entries =
        [
            new() { Url = Url, ETag = "\"some-tag\"", Body = "{}", StoredAt = storedAt }
        ];

        Directory.CreateDirectory(Path.GetDirectoryName(cacheFilePath)!);
        await using FileStream file = File.Create(cacheFilePath);
        await using BrotliStream compressor = new(file, CompressionLevel.Fastest);
        await MemoryPackSerializer.SerializeAsync(compressor, entries);
    }
}
