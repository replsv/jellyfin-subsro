using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.SubsRo.Utilities;

/// <summary>
/// Keeps the search and archive caches from growing without bound.
/// </summary>
internal static class CacheCleanup
{
    /// <summary>How long a leftover temp file may live; a download never takes this long.</summary>
    public static readonly TimeSpan TempFileLifetime = TimeSpan.FromHours(1);

    /// <summary>
    /// Removes expired entries, then the oldest ones until at most
    /// <paramref name="maxEntries"/> are left.
    /// </summary>
    /// <typeparam name="TValue">The type of the cached values.</typeparam>
    /// <param name="cache">The cache, with the time each entry was added.</param>
    /// <param name="utcNow">The current time.</param>
    /// <param name="maxAge">How long an entry is valid.</param>
    /// <param name="maxEntries">The most entries to keep.</param>
    /// <returns>The number of entries removed.</returns>
    public static int Trim<TValue>(
        ConcurrentDictionary<string, (DateTime Time, TValue Value)> cache,
        DateTime utcNow,
        TimeSpan maxAge,
        int maxEntries
    )
    {
        var removed = 0;
        foreach (var (key, entry) in cache)
        {
            if (utcNow - entry.Time >= maxAge && cache.TryRemove(key, out _))
            {
                removed++;
            }
        }

        var excess = cache.Count - maxEntries;
        if (excess > 0)
        {
            foreach (var (key, _) in cache.OrderBy(e => e.Value.Time).Take(excess))
            {
                if (cache.TryRemove(key, out _))
                {
                    removed++;
                }
            }
        }

        return removed;
    }

    /// <summary>
    /// Deletes cached archives older than <paramref name="maxAge"/> and temp files left behind
    /// by interrupted writes.
    /// </summary>
    /// <param name="directory">The archive cache directory.</param>
    /// <param name="maxAge">How long an archive is valid.</param>
    /// <param name="utcNow">The current time.</param>
    /// <param name="logger">The logger.</param>
    /// <returns>The number of files deleted.</returns>
    public static int DeleteExpiredFiles(
        string directory,
        TimeSpan maxAge,
        DateTime utcNow,
        ILogger logger
    )
    {
        if (!Directory.Exists(directory))
        {
            return 0;
        }

        var deleted = 0;
        try
        {
            foreach (var file in Directory.EnumerateFiles(directory))
            {
                var lifetime = file.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)
                    ? TempFileLifetime
                    : maxAge;
                try
                {
                    if (utcNow - File.GetLastWriteTimeUtc(file) >= lifetime)
                    {
                        File.Delete(file);
                        deleted++;
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // in use or not ours to delete; the next cleanup tries again
                    logger.LogDebug(ex, "Subs.ro: Could not delete cached file {File}", file);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Subs.ro: Could not clean up the archive cache");
        }

        if (deleted > 0)
        {
            logger.LogDebug("Subs.ro: Deleted {Count} expired cached archives", deleted);
        }

        return deleted;
    }
}
