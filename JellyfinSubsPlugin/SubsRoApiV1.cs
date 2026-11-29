using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Jellyfin.Plugin.SubsRo.Converters;
using Jellyfin.Plugin.SubsRo.Models;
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
    private static readonly TimeSpan SearchCacheDuration = TimeSpan.FromHours(6);
    private static readonly TimeSpan ArchiveCacheDuration = TimeSpan.FromDays(14);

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
    /// <param name="searchField">The search field (imdbid, tmdbid, title, release).</param>
    /// <param name="value">The search value.</param>
    /// <param name="language">Optional language filter.</param>
    /// <param name="apiKey">The API key.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The search response.</returns>
    /// <exception cref="QuotaExceededException">The API quota is used up.</exception>
    public async Task<SearchResponse?> SearchSubtitlesAsync(
        string searchField,
        string value,
        string? language,
        string apiKey,
        CancellationToken cancellationToken
    )
    {
        var url = $"{_baseUrl}/search/{searchField}/{Uri.EscapeDataString(value)}";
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
        if (response != null)
        {
            _searchCache[url] = (DateTime.UtcNow, response);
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
    public async Task<Stream?> DownloadSubtitleAsync(
        int id,
        string apiKey,
        CancellationToken cancellationToken
    )
    {
        var cacheFile = Path.Combine(_archiveCachePath, $"{id}.bin");
        if (
            File.Exists(cacheFile)
            && DateTime.UtcNow - File.GetLastWriteTimeUtc(cacheFile) < ArchiveCacheDuration
        )
        {
            _logger.LogDebug("Subs.ro: Using cached archive for subtitle {Id}", id);
            return new MemoryStream(
                await File.ReadAllBytesAsync(cacheFile, cancellationToken).ConfigureAwait(false)
            );
        }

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
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Error downloading subtitle {Id}", id);
            return null;
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                var content = await response
                    .Content.ReadAsStringAsync(cancellationToken)
                    .ConfigureAwait(false);
                ThrowIfQuotaExceeded(response, content);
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

            try
            {
                Directory.CreateDirectory(_archiveCachePath);
                await File.WriteAllBytesAsync(cacheFile, bytes, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (IOException ex)
            {
                _logger.LogWarning(ex, "Subs.ro: Could not cache archive {Id}", id);
            }

            return new MemoryStream(bytes);
        }
    }

    /// <summary>
    /// Get API quota information.
    /// </summary>
    /// <param name="apiKey">The API key.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The quota response.</returns>
    public async Task<QuotaResponse?> GetQuotaAsync(
        string apiKey,
        CancellationToken cancellationToken
    )
    {
        var url = $"{_baseUrl}/quota";
        try
        {
            return await SendRequestAsync<QuotaResponse>(url, apiKey, cancellationToken)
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
        CancellationToken cancellationToken
    )
        where T : BaseResponse
    {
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
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Error sending request to {Url}", url);
            return null;
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                ThrowIfQuotaExceeded(response, content);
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

    private void ThrowIfQuotaExceeded(HttpResponseMessage response, string content)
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

        string? message = null;
        try
        {
            message = JsonSerializer.Deserialize<BaseResponse>(content, JsonOptions)?.Message;
        }
        catch (JsonException)
        {
            // not JSON; keep the default message
        }

        throw new QuotaExceededException(retryAfter, message);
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
