using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Jellyfin.Plugin.SubsRo.Converters;
using Jellyfin.Plugin.SubsRo.Exceptions;
using Jellyfin.Plugin.SubsRo.Models;
using Jellyfin.Plugin.SubsRo.Utilities;
using MediaBrowser.Common.Configuration;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.SubsRo;

/// <summary>
/// API client for Subs.ro.
/// </summary>
/// <remarks>
/// Every search and download counts against the API quota, so search results are cached in
/// memory and downloaded archives on disk. A refused request because of quota or rate limiting
/// throws <see cref="QuotaExceededException"/> so callers can pause and retry later.
/// </remarks>
public sealed class SubsRoApiV1
{
    private const string _apiVersion = "v1.0";
    private const string _baseUrl = $"https://api.subs.ro/{_apiVersion}";
    private static readonly TimeSpan SearchCacheDuration = TimeSpan.FromHours(1);
    private static readonly TimeSpan ArchiveCacheDuration = TimeSpan.FromDays(1);
    private static readonly TimeSpan ArchiveCleanupInterval = TimeSpan.FromHours(6);
    private const int MaxSearchCacheEntries = 500;
    private static readonly TimeSpan DefaultQuotaBackoff = TimeSpan.FromMinutes(30);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new CustomDateTimeConverter() },
    };

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<SubsRoApiV1> _logger;
    private readonly string _archiveCachePath;
    private readonly ConcurrentDictionary<
        string,
        (DateTime Time, SearchResponse Response)
    > _searchCache = new();
    private readonly ConcurrentDictionary<int, SemaphoreSlim> _archiveLocks = new();
    private readonly object _quotaLock = new();
    private long _lastArchiveCleanupTicks;
    private string? _quotaBlockedKey;
    private DateTime _quotaBlockedUntil;

    /// <summary>
    /// Initializes a new instance of the <see cref="SubsRoApiV1"/> class.
    /// </summary>
    /// <param name="httpClientFactory">The HTTP client factory.</param>
    /// <param name="applicationPaths">The application paths.</param>
    /// <param name="logger">The logger.</param>
    public SubsRoApiV1(
        IHttpClientFactory httpClientFactory,
        IApplicationPaths applicationPaths,
        ILogger<SubsRoApiV1> logger
    )
    {
        _httpClientFactory = httpClientFactory;
        _logger = logger;
        _archiveCachePath = Path.Combine(applicationPaths.CachePath, "subsro", "archives");
    }

    /// <summary>
    /// Search for subtitles.
    /// </summary>
    /// <param name="searchField">The search field.</param>
    /// <param name="value">The search value.</param>
    /// <param name="language">Optional language filter.</param>
    /// <param name="apiKey">The API key.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The search response.</returns>
    /// <exception cref="QuotaExceededException">The API quota is used up.</exception>
    /// <exception cref="InvalidApiKeyException">The API key was refused.</exception>
    /// <exception cref="ServiceUnavailableException">The API could not answer.</exception>
    public async Task<SearchResponse?> SearchSubtitlesAsync(
        SearchField searchField,
        string value,
        string? language,
        string apiKey,
        CancellationToken cancellationToken
    )
    {
        var url = $"{_baseUrl}/search/{searchField.ToApiValue()}/{Uri.EscapeDataString(value)}";
        if (!string.IsNullOrEmpty(language))
        {
            url += $"?language={language}";
        }

        if (
            _searchCache.TryGetValue(url, out var cached)
            && DateTime.UtcNow - cached.Time < SearchCacheDuration
        )
        {
            _logger.LogDebug("Subs.ro: Using cached search result for {Url}", url);
            return cached.Response;
        }

        var response = await SendRequestAsync<SearchResponse>(url, apiKey, cancellationToken)
            .ConfigureAwait(false);
        // Empty results are not cached: a subtitle may be uploaded any minute, and the search
        // would keep missing it for hours
        if (response?.Items is { Count: > 0 })
        {
            _searchCache[url] = (DateTime.UtcNow, response);
            CacheCleanup.Trim(
                _searchCache,
                DateTime.UtcNow,
                SearchCacheDuration,
                MaxSearchCacheEntries
            );
        }

        return response;
    }

    /// <summary>
    /// Get subtitle details by ID.
    /// </summary>
    /// <param name="id">The subtitle ID.</param>
    /// <param name="apiKey">The API key.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The details response.</returns>
    /// <exception cref="QuotaExceededException">The API quota is used up.</exception>
    /// <exception cref="InvalidApiKeyException">The API key was refused.</exception>
    /// <exception cref="ServiceUnavailableException">The API could not answer.</exception>
    public async Task<DetailsResponse?> GetSubtitleDetailsAsync(
        int id,
        string apiKey,
        CancellationToken cancellationToken
    )
    {
        var url = $"{_baseUrl}/subtitle/{id}";
        return await SendRequestAsync<DetailsResponse>(url, apiKey, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Download a subtitle archive. Archives are cached on disk, so a season pack is only
    /// downloaded once for all of its episodes.
    /// </summary>
    /// <param name="id">The subtitle ID.</param>
    /// <param name="apiKey">The API key.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The subtitle archive stream.</returns>
    /// <exception cref="QuotaExceededException">The API quota is used up.</exception>
    /// <exception cref="InvalidApiKeyException">The API key was refused.</exception>
    /// <exception cref="ServiceUnavailableException">The API could not answer.</exception>
    public async Task<Stream?> DownloadSubtitleAsync(
        int id,
        string apiKey,
        CancellationToken cancellationToken
    )
    {
        var cacheFile = Path.Combine(_archiveCachePath, $"{id}.bin");
        var cached = await TryReadCachedArchiveAsync(cacheFile, id, cancellationToken)
            .ConfigureAwait(false);
        if (cached != null)
        {
            return cached;
        }

        // One download per archive at a time.
        var archiveLock = _archiveLocks.GetOrAdd(id, _ => new SemaphoreSlim(1, 1));
        await archiveLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            cached = await TryReadCachedArchiveAsync(cacheFile, id, cancellationToken)
                .ConfigureAwait(false);
            return cached
                ?? await DownloadArchiveAsync(id, apiKey, cacheFile, cancellationToken)
                    .ConfigureAwait(false);
        }
        finally
        {
            archiveLock.Release();
        }
    }

    private async Task<Stream?> TryReadCachedArchiveAsync(
        string cacheFile,
        int id,
        CancellationToken cancellationToken
    )
    {
        try
        {
            if (
                File.Exists(cacheFile)
                && DateTime.UtcNow - File.GetLastWriteTimeUtc(cacheFile) < ArchiveCacheDuration
            )
            {
                var bytes = await File.ReadAllBytesAsync(cacheFile, cancellationToken)
                    .ConfigureAwait(false);
                _logger.LogDebug("Subs.ro: Using cached archive for subtitle {Id}", id);
                return new MemoryStream(bytes);
            }
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "Subs.ro: Could not read cached archive {Id}", id);
        }

        return null;
    }

    private async Task<Stream?> DownloadArchiveAsync(
        int id,
        string apiKey,
        string cacheFile,
        CancellationToken cancellationToken
    )
    {
        ThrowIfQuotaBlocked(apiKey);

        var url = $"{_baseUrl}/subtitle/{id}/download";

        using var httpClient = _httpClientFactory.CreateClient("SubsRo");
        using var request = new HttpRequestMessage(HttpMethod.Get, url);

        AddApiKeyHeader(request, apiKey);

        HttpResponseMessage response;
        try
        {
            response = await httpClient
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new ServiceUnavailableException(null, innerException: ex);
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                var content = await response
                    .Content.ReadAsStringAsync(cancellationToken)
                    .ConfigureAwait(false);
                ThrowIfQuotaExceeded(response, content, apiKey);
                ApiErrors.ThrowIfRefused(response.StatusCode, content);
                _logger.LogWarning(
                    "Failed to download subtitle {Id}: {StatusCode}",
                    id,
                    response.StatusCode
                );
                return null;
            }

            var bytes = await response
                .Content.ReadAsByteArrayAsync(cancellationToken)
                .ConfigureAwait(false);

            await TryCacheArchiveAsync(cacheFile, id, bytes, cancellationToken)
                .ConfigureAwait(false);
            return new MemoryStream(bytes);
        }
    }

    /// <summary>
    /// Deletes expired archives from disk, at most once per interval. Expired archives are never
    /// read again, so without this the cache folder only grows.
    /// </summary>
    private void CleanUpArchivesIfDue()
    {
        var now = DateTime.UtcNow;
        var last = Interlocked.Read(ref _lastArchiveCleanupTicks);
        if (
            (last != 0 && now - new DateTime(last, DateTimeKind.Utc) < ArchiveCleanupInterval)
            || Interlocked.CompareExchange(ref _lastArchiveCleanupTicks, now.Ticks, last) != last
        )
        {
            return;
        }

        CacheCleanup.DeleteExpiredFiles(_archiveCachePath, ArchiveCacheDuration, now, _logger);
    }

    private async Task TryCacheArchiveAsync(
        string cacheFile,
        int id,
        byte[] bytes,
        CancellationToken cancellationToken
    )
    {
        CleanUpArchivesIfDue();

        var tempFile = $"{cacheFile}.{Guid.NewGuid():N}.tmp";
        try
        {
            Directory.CreateDirectory(_archiveCachePath);
            await File.WriteAllBytesAsync(tempFile, bytes, cancellationToken).ConfigureAwait(false);
            File.Move(tempFile, cacheFile, overwrite: true);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "Subs.ro: Could not cache archive {Id}", id);
            try
            {
                File.Delete(tempFile);
            }
            catch (Exception)
            {
                // best effort cleanup
            }
        }
    }

    /// <summary>
    /// Get API quota information.
    /// </summary>
    /// <param name="apiKey">The API key.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The quota response.</returns>
    /// <exception cref="InvalidApiKeyException">The API key was refused.</exception>
    /// <exception cref="ServiceUnavailableException">The API could not answer.</exception>
    public async Task<QuotaResponse?> GetQuotaAsync(
        string apiKey,
        CancellationToken cancellationToken
    )
    {
        var url = $"{_baseUrl}/quota";
        try
        {
            return await SendRequestAsync<QuotaResponse>(
                    url,
                    apiKey,
                    cancellationToken,
                    honorQuotaBlock: false
                )
                .ConfigureAwait(false);
        }
        catch (QuotaExceededException)
        {
            return null;
        }
    }

    private async Task<T?> SendRequestAsync<T>(
        string url,
        string apiKey,
        CancellationToken cancellationToken,
        bool honorQuotaBlock = true
    )
        where T : BaseResponse
    {
        if (honorQuotaBlock)
        {
            ThrowIfQuotaBlocked(apiKey);
        }

        using var httpClient = _httpClientFactory.CreateClient("SubsRo");
        using var request = new HttpRequestMessage(HttpMethod.Get, url);

        AddApiKeyHeader(request, apiKey);

        HttpResponseMessage response;
        string content;
        try
        {
            response = await httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
            content = await response
                .Content.ReadAsStringAsync(cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new ServiceUnavailableException(null, innerException: ex);
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                ThrowIfQuotaExceeded(response, content, apiKey);
                ApiErrors.ThrowIfRefused(response.StatusCode, content);
                _logger.LogWarning(
                    "API request failed: {StatusCode} - {Content}",
                    response.StatusCode,
                    content
                );
                return null;
            }

            try
            {
                return JsonSerializer.Deserialize<T>(content, JsonOptions);
            }
            catch (JsonException ex)
            {
                _logger.LogError(ex, "Invalid response from {Url}", url);
                return null;
            }
        }
    }

    private void ThrowIfQuotaExceeded(HttpResponseMessage response, string content, string apiKey)
    {
        var isQuotaError =
            response.StatusCode == HttpStatusCode.TooManyRequests
            || (
                response.StatusCode
                    is HttpStatusCode.Forbidden
                        or HttpStatusCode.PaymentRequired
                        or HttpStatusCode.Unauthorized
                && (
                    content.Contains("quota", StringComparison.OrdinalIgnoreCase)
                    || content.Contains("limit", StringComparison.OrdinalIgnoreCase)
                )
            );

        if (!isQuotaError)
        {
            return;
        }

        var retryAfter = GetRetryAfter(response.Headers.RetryAfter);
        _logger.LogWarning(
            "Subs.ro: API quota or rate limit reached ({StatusCode}), retry after {RetryAfter}: {Content}",
            (int)response.StatusCode,
            retryAfter?.ToString() ?? "unknown",
            content
        );

        var message = ApiErrors.ReadMessage(content);

        retryAfter ??= DefaultQuotaBackoff;
        lock (_quotaLock)
        {
            _quotaBlockedKey = apiKey;
            _quotaBlockedUntil = DateTime.UtcNow + retryAfter.Value;
        }

        throw new QuotaExceededException(retryAfter, message);
    }

    /// <summary>
    /// Fails fast without calling the API while a previous request reported the quota as used
    /// up. Requests are refused anyway, so there is no point in sending them.
    /// </summary>
    private void ThrowIfQuotaBlocked(string apiKey)
    {
        TimeSpan remaining;
        lock (_quotaLock)
        {
            remaining = _quotaBlockedUntil - DateTime.UtcNow;
            if (_quotaBlockedKey != apiKey || remaining <= TimeSpan.Zero)
            {
                return;
            }
        }

        throw new QuotaExceededException(remaining, "Subs.ro API quota exceeded, not retrying yet");
    }

    private static TimeSpan? GetRetryAfter(RetryConditionHeaderValue? header)
    {
        if (header?.Delta is { } delta)
        {
            return delta;
        }

        if (header?.Date is { } date)
        {
            var wait = date - DateTimeOffset.UtcNow;
            return wait > TimeSpan.Zero ? wait : TimeSpan.Zero;
        }

        return null;
    }

    private void AddApiKeyHeader(HttpRequestMessage request, string apiKey)
    {
        if (!string.IsNullOrEmpty(apiKey))
        {
            request.Headers.Add("X-Subs-Api-Key", apiKey);
        }
    }
}
