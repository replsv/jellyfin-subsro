using System.Collections.Concurrent;
using Jellyfin.Plugin.SubsRo.Utilities;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.SubsRo.Tests;

public sealed class CacheCleanupTests : IDisposable
{
    private static readonly DateTime Now = new(2026, 1, 15, 12, 0, 0, DateTimeKind.Utc);
    private static readonly TimeSpan MaxAge = TimeSpan.FromHours(6);

    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        $"subsro-tests-{Guid.NewGuid():N}"
    );

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    private static ConcurrentDictionary<string, (DateTime Time, string Value)> Cache(
        params (string Key, TimeSpan Age)[] entries
    )
    {
        var cache = new ConcurrentDictionary<string, (DateTime, string)>();
        foreach (var (key, age) in entries)
        {
            cache[key] = (Now - age, key);
        }

        return cache;
    }

    private string CreateFile(string name, TimeSpan age)
    {
        Directory.CreateDirectory(_directory);
        var path = Path.Combine(_directory, name);
        File.WriteAllText(path, "x");
        File.SetLastWriteTimeUtc(path, Now - age);
        return path;
    }

    [Fact]
    public void Trim_RemovesExpiredEntries()
    {
        var cache = Cache(
            ("fresh", TimeSpan.FromHours(1)),
            ("old", TimeSpan.FromHours(7)),
            ("older", TimeSpan.FromDays(3))
        );

        var removed = CacheCleanup.Trim(cache, Now, MaxAge, 100);

        Assert.Equal(2, removed);
        Assert.Equal(["fresh"], cache.Keys);
    }

    [Fact]
    public void Trim_EntryExactlyAtMaxAge_IsExpired()
    {
        var cache = Cache(("edge", MaxAge));

        Assert.Equal(1, CacheCleanup.Trim(cache, Now, MaxAge, 100));
    }

    [Fact]
    public void Trim_OverTheLimit_RemovesTheOldestFirst()
    {
        var cache = Cache(
            ("a", TimeSpan.FromMinutes(50)),
            ("b", TimeSpan.FromMinutes(40)),
            ("c", TimeSpan.FromMinutes(30)),
            ("d", TimeSpan.FromMinutes(20)),
            ("e", TimeSpan.FromMinutes(10))
        );

        var removed = CacheCleanup.Trim(cache, Now, MaxAge, 3);

        Assert.Equal(2, removed);
        Assert.Equal(["c", "d", "e"], cache.Keys.Order());
    }

    [Fact]
    public void Trim_NothingToRemove_LeavesTheCacheAlone()
    {
        var cache = Cache(("a", TimeSpan.FromMinutes(5)), ("b", TimeSpan.FromMinutes(1)));

        Assert.Equal(0, CacheCleanup.Trim(cache, Now, MaxAge, 2));
        Assert.Equal(2, cache.Count);
    }

    [Fact]
    public void Trim_EmptyCache_IsFine()
    {
        Assert.Equal(0, CacheCleanup.Trim(Cache(), Now, MaxAge, 10));
    }

    [Fact]
    public void DeleteExpiredFiles_DeletesOnlyExpiredArchives()
    {
        var fresh = CreateFile("1.bin", TimeSpan.FromDays(1));
        var expired = CreateFile("2.bin", TimeSpan.FromDays(15));

        var deleted = CacheCleanup.DeleteExpiredFiles(
            _directory,
            TimeSpan.FromDays(14),
            Now,
            NullLogger.Instance
        );

        Assert.Equal(1, deleted);
        Assert.True(File.Exists(fresh));
        Assert.False(File.Exists(expired));
    }

    [Fact]
    public void DeleteExpiredFiles_DeletesStaleTempFilesSoonerThanArchives()
    {
        var staleTemp = CreateFile("3.bin.abc.tmp", TimeSpan.FromHours(2));
        var activeTemp = CreateFile("4.bin.def.tmp", TimeSpan.FromMinutes(5));
        var archive = CreateFile("5.bin", TimeSpan.FromHours(2));

        var deleted = CacheCleanup.DeleteExpiredFiles(
            _directory,
            TimeSpan.FromDays(14),
            Now,
            NullLogger.Instance
        );

        Assert.Equal(1, deleted);
        Assert.False(File.Exists(staleTemp));
        Assert.True(File.Exists(activeTemp));
        Assert.True(File.Exists(archive));
    }

    [Fact]
    public void DeleteExpiredFiles_MissingDirectory_IsFine()
    {
        Assert.Equal(
            0,
            CacheCleanup.DeleteExpiredFiles(
                _directory,
                TimeSpan.FromDays(14),
                Now,
                NullLogger.Instance
            )
        );
    }
}
