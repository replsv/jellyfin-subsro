using Jellyfin.Plugin.SubsRo.Extensions;
using Jellyfin.Plugin.SubsRo.Models;
using Jellyfin.Plugin.SubsRo.Utilities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Subtitles;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Providers;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.SubsRo;

public sealed class SubsRoDownloader : ISubtitleProvider
{
    private readonly ILogger<SubsRoDownloader> _logger;
    private readonly SubsRoApiV1 _apiV1;
    private readonly ILibraryManager _libraryManager;

    public SubsRoDownloader(
        ILogger<SubsRoDownloader> logger,
        SubsRoApiV1 apiV1,
        ILibraryManager libraryManager
    )
    {
        Instance = this;
        _logger = logger;
        _apiV1 = apiV1;
        _libraryManager = libraryManager;
        _logger.LogInformation("SubsRoDownloader initialized");
    }

    public static SubsRoDownloader? Instance { get; private set; }

    public string Name => "Subs.ro";

    public IEnumerable<VideoContentType> SupportedMediaTypes =>
        [VideoContentType.Movie, VideoContentType.Episode];

    /// <inheritdoc />
    public async Task<SubtitleResponse> GetSubtitles(string id, CancellationToken cancellationToken)
    {
        _logger.LogInformation("Subs.ro: Getting subtitles for ID: {Id}", id);

        // Format: "subsro-{subtitleId}-{language}" (old movies, backward compat)
        //     or: "subsro-{subtitleId}-{language}-S##E##" (series)
        //     or: "subsro-{subtitleId}-{language}-{encodedFileName}" (movies)
        var parts = id.Split('-', 4); // Limit to 4 parts to handle filenames with dashes
        if (parts.Length < 3 || parts[0] != "subsro" || !int.TryParse(parts[1], out var subtitleId))
        {
            throw new ArgumentException($"Invalid subtitle ID format: {id}", nameof(id));
        }

        var language = parts[2];

        int? seasonNumber = null;
        int? episodeNumber = null;
        string? mediaFileName = null;

        if (parts.Length >= 4)
        {
            var extraInfo = parts[3];
            var decodedInfo = Uri.UnescapeDataString(extraInfo);
            var seMatch = System.Text.RegularExpressions.Regex.Match(
                decodedInfo,
                @"[Ss](\d+)[Ee](\d+)"
            );

            // episode or movie
            if (seMatch.Success)
            {
                seasonNumber = int.Parse(seMatch.Groups[1].Value);
                episodeNumber = int.Parse(seMatch.Groups[2].Value);

                if (!System.Text.RegularExpressions.Regex.IsMatch(extraInfo, @"^S\d+E\d+$"))
                {
                    mediaFileName = decodedInfo;
                    _logger.LogInformation(
                        "Subs.ro: Extracting subtitle for Season {Season}, Episode {Episode} from media filename: {FileName}",
                        seasonNumber,
                        episodeNumber,
                        mediaFileName
                    );
                }
                else
                {
                    _logger.LogInformation(
                        "Subs.ro: Extracting subtitle for Season {Season}, Episode {Episode}",
                        seasonNumber,
                        episodeNumber
                    );
                }
            }
            else
            {
                mediaFileName = decodedInfo;
                _logger.LogInformation(
                    "Subs.ro: Extracting subtitle for movie: {FileName}",
                    mediaFileName
                );
            }
        }

        var apiKey = GetApiKey();

        if (string.IsNullOrEmpty(apiKey))
        {
            _logger.LogWarning("API key not configured");
            return new SubtitleResponse();
        }

        Stream? archiveStream;
        try
        {
            archiveStream = await _apiV1
                .DownloadSubtitleAsync(subtitleId, apiKey, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (QuotaExceededException ex)
        {
            _logger.LogWarning(
                "Subs.ro: Not downloading subtitle {Id}, {Message}",
                subtitleId,
                ex.Message
            );
            return new SubtitleResponse();
        }

        if (archiveStream == null)
        {
            _logger.LogWarning("Failed to download subtitle archive for ID: {Id}", subtitleId);
            return new SubtitleResponse();
        }

        try
        {
            var subtitleContent = await ExtractSubtitleFromArchive(
                    archiveStream,
                    seasonNumber,
                    episodeNumber,
                    mediaFileName,
                    cancellationToken
                )
                .ConfigureAwait(false);

            if (subtitleContent == null)
            {
                _logger.LogWarning("No subtitle file found in archive for ID: {Id}", subtitleId);
                return new SubtitleResponse();
            }

            return new SubtitleResponse
            {
                Format = GetSubtitleFormat(subtitleContent.FileName),
                Language = language,
                Stream = new MemoryStream(
                    SubtitleEncoding.EnsureUtf8(
                        subtitleContent.FileName,
                        subtitleContent.Content,
                        _logger
                    )
                ),
            };
        }
        finally
        {
            await archiveStream.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public async Task<IEnumerable<RemoteSubtitleInfo>> Search(
        SubtitleSearchRequest request,
        CancellationToken cancellationToken
    )
    {
        _logger.LogInformation(
            "Subs.ro: Search called for: {Name}, ContentType: {ContentType}, Language: {Language}, SeriesName: {SeriesName}",
            request.Name,
            request.ContentType,
            request.Language,
            request.SeriesName
        );

        try
        {
            var ranked = await SearchRankedAsync(request, cancellationToken).ConfigureAwait(false);

            // Jellyfin's automatic download only takes results marked as a perfect match, so
            // mark the best one when it fits the file well enough.
            var minScore = SubsRoPlugin.Instance?.Configuration.MinMatchScore ?? 0;
            if (ranked.Count > 0 && ranked[0].Score >= minScore)
            {
                ranked[0].Info.IsHashMatch = true;
            }

            _logger.LogInformation("Subs.ro: Returning {Count} subtitle results", ranked.Count);
            return ranked.Select(r => r.Info).ToList();
        }
        catch (QuotaExceededException ex)
        {
            _logger.LogWarning("Subs.ro: Not searching, {Message}", ex.Message);
            return Array.Empty<RemoteSubtitleInfo>();
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogError(ex, "Subs.ro: Error searching for subtitles");
            return Array.Empty<RemoteSubtitleInfo>();
        }
    }

    /// <summary>
    /// Searches subs.ro and returns results best match first. Results that cannot fit the
    /// episode (wrong season, episode missing from the pack) are left out.
    /// </summary>
    /// <param name="request">The search request.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The ranked results.</returns>
    /// <exception cref="QuotaExceededException">The API quota is used up.</exception>
    internal async Task<List<RankedSubtitle>> SearchRankedAsync(
        SubtitleSearchRequest request,
        CancellationToken cancellationToken
    )
    {
        var apiKey = GetApiKey();
        if (string.IsNullOrEmpty(apiKey))
        {
            _logger.LogWarning("Subs.ro: API key not configured - cannot search for subtitles");
            return [];
        }

        var (items, searchField) = await SearchItemsAsync(request, apiKey, cancellationToken)
            .ConfigureAwait(false);

        var isEpisode = request.ContentType == VideoContentType.Episode;
        var mediaFileName = string.IsNullOrEmpty(request.MediaPath)
            ? null
            : Path.GetFileNameWithoutExtension(request.MediaPath);

        var ranked = items
            .Select(item =>
                (
                    Item: item,
                    Score: SubtitleRanker.GetScore(
                        item,
                        mediaFileName,
                        // An ID lookup already returns the right movie
                        isEpisode || searchField.IsId()
                            ? null
                            : request.ProductionYear,
                        isEpisode ? request.ParentIndexNumber : null,
                        isEpisode ? request.IndexNumber : null
                    )
                )
            )
            .Where(s => s.Score >= 0)
            .OrderByDescending(s => s.Score)
            .ThenByDescending(s => s.Item.CreatedAt)
            .ToList();

        var results = new List<RankedSubtitle>();
        foreach (var (item, score) in ranked)
        {
            // Mapping also applies the season filter, so it may return nothing for an item
            var info = new List<SubtitleItem> { item }
                .ToRemoteSubtitleInfo(request, Name, _logger)
                .FirstOrDefault();
            if (info != null)
            {
                info.Comment = $"{item.Description} (match score {score})";
                results.Add(new RankedSubtitle(info, item, score));
            }
        }

        return results;
    }

    /// <summary>
    /// Searches by IMDb ID, then TMDb ID, then title, using the first that finds anything.
    /// </summary>
    /// <returns>The items and the field they were found by.</returns>
    private async Task<(List<SubtitleItem> Items, SearchField? SearchField)> SearchItemsAsync(
        SubtitleSearchRequest request,
        string apiKey,
        CancellationToken cancellationToken
    )
    {
        var language = NormalizeLanguage(request.Language);

        // For episodes Jellyfin passes the episode's own provider ids and title,
        // but subs.ro indexes TV subtitles by series, so search with the series' data.
        var series =
            request.ContentType == VideoContentType.Episode ? ResolveSeries(request) : null;

        var imdbId =
            series?.GetProviderId(MetadataProvider.Imdb)
            ?? request.GetProviderId(MetadataProvider.Imdb);
        if (!string.IsNullOrEmpty(imdbId))
        {
            _logger.LogDebug("Searching by IMDb ID: {ImdbId}", imdbId);
            var response = await _apiV1
                .SearchSubtitlesAsync(
                    SearchField.ImdbId,
                    imdbId,
                    language,
                    apiKey,
                    cancellationToken
                )
                .ConfigureAwait(false);
            if (response?.Items is { Count: > 0 })
            {
                return (response.Items, SearchField.ImdbId);
            }
        }

        var tmdbId =
            series?.GetProviderId(MetadataProvider.Tmdb)
            ?? request.GetProviderId(MetadataProvider.Tmdb);
        if (!string.IsNullOrEmpty(tmdbId))
        {
            _logger.LogDebug("Searching by TMDb ID: {TmdbId}", tmdbId);
            var response = await _apiV1
                .SearchSubtitlesAsync(
                    SearchField.TmdbId,
                    tmdbId,
                    language,
                    apiKey,
                    cancellationToken
                )
                .ConfigureAwait(false);
            if (response?.Items is { Count: > 0 })
            {
                return (response.Items, SearchField.TmdbId);
            }
        }

        var title =
            request.ContentType == VideoContentType.Episode
                ? series?.Name ?? request.SeriesName
                : request.Name;
        if (!string.IsNullOrEmpty(title))
        {
            _logger.LogDebug("Searching by title: {Title}", title);
            var response = await _apiV1
                .SearchSubtitlesAsync(SearchField.Title, title, language, apiKey, cancellationToken)
                .ConfigureAwait(false);
            if (response?.Items != null)
            {
                return (response.Items, SearchField.Title);
            }
        }

        return ([], null);
    }

    private Series? ResolveSeries(SubtitleSearchRequest request)
    {
        if (string.IsNullOrEmpty(request.MediaPath))
        {
            return null;
        }

        try
        {
            if (_libraryManager.FindByPath(request.MediaPath, false) is not Episode episode)
            {
                _logger.LogDebug("Subs.ro: No episode found for path: {Path}", request.MediaPath);
                return null;
            }

            var series = episode.Series;
            _logger.LogDebug(
                "Subs.ro: Resolved series {Series} (IMDb: {ImdbId}, TMDb: {TmdbId})",
                series?.Name,
                series?.GetProviderId(MetadataProvider.Imdb),
                series?.GetProviderId(MetadataProvider.Tmdb)
            );
            return series;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                ex,
                "Subs.ro: Failed to resolve series for path: {Path}",
                request.MediaPath
            );
            return null;
        }
    }

    /// <summary>
    /// Called when configuration changes.
    /// </summary>
    public void ConfigurationChanged()
    {
        _logger.LogInformation("Subs.ro: Configuration changed, validating API key");
        var apiKey = GetApiKey();
        if (string.IsNullOrEmpty(apiKey))
        {
            _logger.LogWarning("Subs.ro: API key is empty after configuration change");
        }
        else
        {
            _logger.LogInformation(
                "Subs.ro: API key is configured ({Length} characters)",
                apiKey.Length
            );
        }
    }

    private async Task<SubtitleFile?> ExtractSubtitleFromArchive(
        Stream archiveStream,
        int? seasonNumber,
        int? episodeNumber,
        string? mediaFileName,
        CancellationToken cancellationToken
    )
    {
        try
        {
            var buffer = new byte[8];
            await archiveStream.ReadAsync(buffer, 0, 8, cancellationToken).ConfigureAwait(false);
            archiveStream.Position = 0;

            if (buffer[0] == 0x50 && buffer[1] == 0x4B)
            {
                return await ArchiveExtractor.ExtractFromZipAsync(
                    archiveStream,
                    episodeNumber,
                    mediaFileName,
                    _logger,
                    cancellationToken
                );
            }

            if (buffer[0] == 0x52 && buffer[1] == 0x61 && buffer[2] == 0x72 && buffer[3] == 0x21)
            {
                return await ArchiveExtractor.ExtractFromRarAsync(
                    archiveStream,
                    episodeNumber,
                    mediaFileName,
                    _logger,
                    cancellationToken
                );
            }

            _logger.LogWarning("Unknown archive format");
            return null;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error extracting subtitle from archive");
            return null;
        }
    }

    private string? GetApiKey()
    {
        return SubsRoPlugin.Instance?.Configuration.ApiKey;
    }

    private string? NormalizeLanguage(string language)
    {
        if (string.IsNullOrEmpty(language))
        {
            return null;
        }

        // API spec enum: [ro, en, ita, fra, ger, ung, gre, por, spa, alt]
        return language.ToLowerInvariant() switch
        {
            // Romanian
            "ro" or "rom" or "ron" or "rum" => "ro",
            // English
            "en" or "eng" => "en",
            // Italian
            "it" or "ita" => "ita",
            // French
            "fr" or "fre" or "fra" => "fra",
            // German
            "de" or "ger" or "deu" => "ger",
            // Hungarian
            "hu" or "hun" or "ung" => "ung",
            // Greek
            "el" or "gre" or "ell" => "gre",
            // Portuguese
            "pt" or "por" => "por",
            // Spanish
            "es" or "spa" => "spa",
            // Other/Unknown - map to 'alt' (Other)
            _ => "alt",
        };
    }

    private string GetSubtitleFormat(string fileName)
    {
        var extension = Path.GetExtension(fileName).ToLowerInvariant();
        return extension switch
        {
            ".srt" => "srt",
            ".sub" => "sub",
            ".ssa" => "ssa",
            ".ass" => "ass",
            ".vtt" => "vtt",
            _ => "srt",
        };
    }
}
