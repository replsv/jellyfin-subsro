using System.Text;
using Jellyfin.Data.Enums;
using Jellyfin.Plugin.SubsRo.Feed;
using Jellyfin.Plugin.SubsRo.Models;
using Jellyfin.Plugin.SubsRo.Utilities;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.IO;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Subtitles;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.IO;
using MediaBrowser.Model.Providers;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.SubsRo.AutoDownload;

/// <summary>
/// Result of processing one queued item.
/// </summary>
public enum ProcessOutcome
{
    /// <summary>A subtitle was saved.</summary>
    Added,

    /// <summary>The item already has a Romanian subtitle.</summary>
    AlreadyHas,

    /// <summary>The item doesn't need one (gone, Romanian audio, not a video).</summary>
    Skipped,

    /// <summary>No suitable subtitle on subs.ro yet.</summary>
    NoMatch,

    /// <summary>Metadata isn't ready yet; try again later.</summary>
    NotReady,
}

/// <summary>
/// Result of <see cref="AutoSubtitleService.ProcessAsync(Guid, TimeSpan, CancellationToken)"/>.
/// </summary>
/// <param name="Outcome">What happened.</param>
/// <param name="NeedsVerify">Whether the subtitle was saved without the sync check because the
/// reference track wasn't ready in time.</param>
public record ProcessResult(ProcessOutcome Outcome, bool NeedsVerify = false);

/// <summary>
/// Result of checking a subtitle that was saved without the sync check.
/// </summary>
public enum VerifyOutcome
{
    /// <summary>It is in sync, or there's nothing to check against.</summary>
    Unchanged,

    /// <summary>Its timing was corrected.</summary>
    Fixed,

    /// <summary>Another subtitle fits better and replaced it.</summary>
    Replaced,

    /// <summary>No subtitle is in sync, so it was removed.</summary>
    Removed,
}

internal record Candidate(
    RankedSubtitle Ranked,
    string Format,
    byte[] Content,
    string? Srt,
    SyncResult? Sync
);

/// <summary>
/// Finds library items without a Romanian subtitle and adds the best fitting one from subs.ro.
/// </summary>
public sealed class AutoSubtitleService
{
    private static readonly TimeSpan MissedUploadsScanInterval = TimeSpan.FromDays(1);

    private readonly ILibraryManager _libraryManager;
    private readonly IMediaSourceManager _mediaSourceManager;
    private readonly ISubtitleManager _subtitleManager;
    private readonly ISubtitleEncoder _subtitleEncoder;
    private readonly IProviderManager _providerManager;
    private readonly IFileSystem _fileSystem;
    private readonly IPathManager _pathManager;
    private readonly SubsRoDownloader _downloader;
    private readonly SubsRoFeed _feed;
    private readonly AutoState _state;
    private readonly ILogger<AutoSubtitleService> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="AutoSubtitleService"/> class.
    /// </summary>
    /// <param name="libraryManager">The library manager.</param>
    /// <param name="mediaSourceManager">The media source manager.</param>
    /// <param name="subtitleManager">The subtitle manager.</param>
    /// <param name="subtitleEncoder">The subtitle encoder.</param>
    /// <param name="providerManager">The provider manager.</param>
    /// <param name="fileSystem">The file system.</param>
    /// <param name="pathManager">The path manager.</param>
    /// <param name="downloader">The subs.ro subtitle provider.</param>
    /// <param name="feed">The subs.ro feed reader.</param>
    /// <param name="state">The queue state.</param>
    /// <param name="logger">The logger.</param>
    public AutoSubtitleService(
        ILibraryManager libraryManager,
        IMediaSourceManager mediaSourceManager,
        ISubtitleManager subtitleManager,
        ISubtitleEncoder subtitleEncoder,
        IProviderManager providerManager,
        IFileSystem fileSystem,
        IPathManager pathManager,
        SubsRoDownloader downloader,
        SubsRoFeed feed,
        AutoState state,
        ILogger<AutoSubtitleService> logger
    )
    {
        _libraryManager = libraryManager;
        _mediaSourceManager = mediaSourceManager;
        _subtitleManager = subtitleManager;
        _subtitleEncoder = subtitleEncoder;
        _providerManager = providerManager;
        _fileSystem = fileSystem;
        _pathManager = pathManager;
        _downloader = downloader;
        _feed = feed;
        _state = state;
        _logger = logger;
    }

    private static Configuration.PluginConfiguration Config =>
        SubsRoPlugin.Instance?.Configuration ?? new Configuration.PluginConfiguration();

    /// <summary>
    /// Reads the subs.ro feeds and queues library items that match new uploads.
    /// If uploads may have been missed since the last check, may also scan the library.
    /// </summary>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The number of items queued.</returns>
    public async Task<int> CheckFeedAsync(CancellationToken cancellationToken)
    {
        var feeds = await _feed.ReadAsync(cancellationToken).ConfigureAwait(false);
        var (watermarks, lastScan) = _state.Read(d =>
            (
                feeds.ToDictionary(
                    f => f.Name,
                    f => d.FeedWatermarks.TryGetValue(f.Name, out var w) ? w : d.FeedWatermark
                ),
                d.LastMissedUploadsScan
            )
        );

        var fresh = new List<FeedItem>();
        var gap = false;
        foreach (var feed in feeds.Where(f => f.Items is { Count: > 0 }))
        {
            var watermark = watermarks[feed.Name];
            fresh.AddRange(feed.Items!.Where(i => watermark == null || i.Published > watermark));

            // Each feed only holds the latest 20 items. If even the oldest one is newer than
            // what we saw last time, uploads in between were missed.
            gap |= watermark != null && feed.Items!.Min(i => i.Published) > watermark;
        }

        var itemIds = new HashSet<Guid>();
        foreach (var feedItem in fresh)
        {
            foreach (var id in FindItemsForFeed(feedItem))
            {
                itemIds.Add(id);
            }
        }

        _state.Update(d =>
        {
            // A new upload may fit items that had no match before
            foreach (var id in itemIds)
            {
                d.NoMatch.Remove(id);
            }

            d.LastFeedCheck = DateTime.UtcNow;

            // Only a feed that was read moves on; one that failed keeps its place, so what was
            // uploaded to it in the meantime is still new when it loads again
            foreach (var feed in feeds.Where(f => f.Items is { Count: > 0 }))
            {
                var newest = feed.Items!.Max(i => i.Published);
                var watermark = watermarks[feed.Name];
                d.FeedWatermarks[feed.Name] =
                    watermark == null || newest > watermark ? newest : watermark.Value;
            }
        });

        var queued = _state.Enqueue(itemIds, QueueReason.NewUpload);
        _logger.LogInformation(
            "Subs.ro: Feed has {Fresh} new uploads, {Matching} library items match, {Queued} newly queued",
            fresh.Count,
            itemIds.Count,
            queued
        );

        if (gap)
        {
            queued += ScanForMissedUploads(lastScan);
        }

        return queued;
    }

    /// <summary>
    /// Scans the library when the feed check was too long ago to see every upload, e.g. after
    /// the server was off for a day. That spends quota across the whole library without anyone
    /// asking, so it needs its own setting and runs at most once a day.
    /// </summary>
    private int ScanForMissedUploads(DateTime? lastScan)
    {
        if (!Config.ScanWhenUploadsMissed)
        {
            _logger.LogWarning(
                "Subs.ro: Feed check was too long ago to see every upload; run \"Find missing Romanian subtitles\" to catch up"
            );
            return 0;
        }

        if (DateTime.UtcNow - lastScan < MissedUploadsScanInterval)
        {
            _logger.LogWarning(
                "Subs.ro: Feed check was too long ago to see every upload; the library was already scanned for that at {Time}",
                lastScan!.Value.ToLocalTime()
            );
            return 0;
        }

        _logger.LogWarning(
            "Subs.ro: Feed check was too long ago to see every upload; scanning the library"
        );
        _state.Update(d => d.LastMissedUploadsScan = DateTime.UtcNow);
        return ScanLibrary();
    }

    /// <summary>
    /// Queues every movie and episode without a Romanian subtitle, except items that had no match
    /// recently.
    /// </summary>
    /// <returns>The number of items queued.</returns>
    public int ScanLibrary()
    {
        var retryAfter = TimeSpan.FromDays(Config.RetryNoMatchDays);
        var noMatch = _state.Read(d => new Dictionary<Guid, DateTime>(d.NoMatch));

        var items = _libraryManager.GetItemList(
            new InternalItemsQuery
            {
                IncludeItemTypes = [BaseItemKind.Movie, BaseItemKind.Episode],
                IsVirtualItem = false,
                Recursive = true,
            }
        );

        var missing = items
            .Where(i => !noMatch.TryGetValue(i.Id, out var at) || DateTime.UtcNow - at > retryAfter)
            .Where(NeedsSubtitle)
            // Newest first, so recent additions get the quota before the back catalog
            .OrderByDescending(i => i.DateCreated)
            .Select(i => i.Id)
            .ToList();

        var queued = _state.Enqueue(missing, QueueReason.LibraryScan);
        _logger.LogInformation(
            "Subs.ro: Library scan found {Missing} of {Total} items without Romanian subtitles, {Queued} newly queued",
            missing.Count,
            items.Count,
            queued
        );
        return queued;
    }

    /// <summary>
    /// Finds and saves the best Romanian subtitle for one item.
    /// </summary>
    /// <param name="itemId">The item id.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>What happened.</returns>
    /// <exception cref="QuotaExceededException">The API quota is used up.</exception>
    public async Task<ProcessOutcome> ProcessAsync(
        Guid itemId,
        CancellationToken cancellationToken
    ) =>
        (
            await ProcessAsync(itemId, TimeSpan.FromMinutes(15), cancellationToken)
                .ConfigureAwait(false)
        ).Outcome;

    /// <summary>
    /// Finds and saves the best Romanian subtitle for one item.
    /// </summary>
    /// <param name="itemId">The item id.</param>
    /// <param name="referenceTimeout">How long reading the sync reference track may take before
    /// saving the best ranked subtitle without the sync check.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>What happened, and whether the sync check was skipped because the reference
    /// track wasn't ready in time (see <see cref="VerifyAsync"/>).</returns>
    /// <exception cref="QuotaExceededException">The API quota is used up.</exception>
    public async Task<ProcessResult> ProcessAsync(
        Guid itemId,
        TimeSpan referenceTimeout,
        CancellationToken cancellationToken
    )
    {
        if (_libraryManager.GetItemById(itemId) is not Video video || video.IsVirtualItem)
        {
            return new ProcessResult(ProcessOutcome.Skipped);
        }

        // A new item is listed before Jellyfin has read its file. Until then it shows no
        // streams at all, so an embedded Romanian subtitle would be missed and a second one
        // added, with no track to check its sync against. A .strm file is never read ahead
        // of playback, so there is nothing to wait for.
        if (!video.IsShortcut && !HasMediaInfo(GetStreams(itemId)))
        {
            _logger.LogInformation(
                "Subs.ro: Jellyfin hasn't read the streams of {Item} yet; trying again later",
                video.Path
            );
            return new ProcessResult(ProcessOutcome.NotReady);
        }

        if (HasRomanianSubtitle(video))
        {
            return new ProcessResult(ProcessOutcome.AlreadyHas);
        }

        if (Config.SkipIfRomanianAudio && HasRomanianAudio(video))
        {
            return new ProcessResult(ProcessOutcome.Skipped);
        }

        var ranked = await SearchAsync(video, cancellationToken).ConfigureAwait(false);
        if (ranked == null)
        {
            return new ProcessResult(ProcessOutcome.NotReady);
        }

        if (ranked.Count == 0)
        {
            _logger.LogInformation("Subs.ro: No Romanian subtitle found for {Item}", video.Path);
            return new ProcessResult(ProcessOutcome.NoMatch);
        }

        var (reference, timedOut) = Config.EnableSyncCheck
            ? await GetReferenceCuesAsync(video, referenceTimeout, cancellationToken)
                .ConfigureAwait(false)
            : (null, false);

        var candidates = await LoadCandidatesAsync(
                video,
                ranked,
                reference == null ? 1 : Math.Max(1, Config.SyncCandidates),
                reference,
                cancellationToken
            )
            .ConfigureAwait(false);
        if (candidates.Count == 0)
        {
            return new ProcessResult(ProcessOutcome.NoMatch);
        }

        var chosen = Choose(candidates, reference, video);
        if (chosen == null)
        {
            return new ProcessResult(ProcessOutcome.NoMatch);
        }

        await SaveAsync(video, chosen, cancellationToken).ConfigureAwait(false);
        _state.Update(d =>
        {
            if (timedOut)
            {
                d.Unverified.Add(video.Id);
                d.VerifyTried.Remove(video.Id);
            }
            else
            {
                d.Unverified.Remove(video.Id);
                d.VerifyTried.Remove(video.Id);
            }
        });
        _logger.LogInformation(
            "Subs.ro: Added Romanian subtitle {Id} ({Name}) to {Item}{Unchecked}",
            chosen.Ranked.Item.Id,
            chosen.Ranked.Info.Name,
            video.Path,
            timedOut
                ? "; the reference track wasn't ready, so sync is checked the next time it plays"
                : string.Empty
        );
        return new ProcessResult(ProcessOutcome.Added, timedOut);
    }

    /// <summary>
    /// Checks a subtitle that was saved without the sync check, once the item's reference track
    /// can be read (Jellyfin extracts it during playback anyway). Searches and archives are cached,
    /// so this uses no extra API quota.
    /// </summary>
    /// <param name="itemId">The item id.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>What changed.</returns>
    public async Task<VerifyOutcome> VerifyAsync(Guid itemId, CancellationToken cancellationToken)
    {
        var addedId = _state.Read(d => d.Added.TryGetValue(itemId, out var id) ? id : (int?)null);
        if (_libraryManager.GetItemById(itemId) is not Video video || addedId == null)
        {
            return VerifyOutcome.Unchanged;
        }

        var (reference, _) = await GetReferenceCuesAsync(
                video,
                TimeSpan.FromMinutes(15),
                cancellationToken
            )
            .ConfigureAwait(false);
        if (reference == null)
        {
            return VerifyOutcome.Unchanged;
        }

        var ranked = await SearchAsync(video, cancellationToken).ConfigureAwait(false) ?? [];
        var candidates = await LoadCandidatesAsync(
                video,
                ranked,
                Math.Max(1, Config.SyncCandidates),
                reference,
                cancellationToken
            )
            .ConfigureAwait(false);

        // Nothing to compare (metadata not ready, no results, downloads failed): that decides
        // nothing about the saved subtitle, so keep it. Empty searches aren't cached, so wait
        // as long as after no match before searching for it again.
        if (candidates.Count == 0)
        {
            _state.Update(d => d.VerifyTried[itemId] = DateTime.UtcNow);
            _logger.LogInformation(
                "Subs.ro: Could not load candidates to check the Romanian subtitle of {Item}; keeping it, checking again in {Days} days",
                video.Name,
                Config.RetryNoMatchDays
            );
            return VerifyOutcome.Unchanged;
        }

        _state.Update(d =>
        {
            d.Unverified.Remove(itemId);
            d.VerifyTried.Remove(itemId);
        });
        var chosen = Choose(candidates, reference, video);
        if (chosen == null)
        {
            var saved = FindRomanianSubtitle(GetStreams(itemId).Where(s => s.IsExternal));
            if (saved != null)
            {
                await _subtitleManager.DeleteSubtitles(video, saved.Index).ConfigureAwait(false);
                Refresh(itemId);
                await ClearSubtitleCacheAfterRescanAsync(video, false, cancellationToken)
                    .ConfigureAwait(false);
            }

            _state.Update(d =>
            {
                d.Added.Remove(itemId);
                d.NoMatch[itemId] = DateTime.UtcNow;
            });
            _logger.LogInformation(
                "Subs.ro: Removed the unchecked Romanian subtitle of {Item}: it isn't in sync",
                video.Path
            );
            return VerifyOutcome.Removed;
        }

        if (chosen.Ranked.Item.Id == addedId && !NeedsTimingFix(chosen))
        {
            _logger.LogInformation(
                "Subs.ro: Checked the Romanian subtitle of {Item}: it is in sync",
                video.Name
            );
            return VerifyOutcome.Unchanged;
        }

        await SaveAsync(video, chosen, cancellationToken).ConfigureAwait(false);
        var outcome =
            chosen.Ranked.Item.Id == addedId ? VerifyOutcome.Fixed : VerifyOutcome.Replaced;
        _logger.LogInformation(
            "Subs.ro: {Outcome} the Romanian subtitle of {Item} after checking sync (now {Id})",
            outcome == VerifyOutcome.Fixed ? "Corrected the timing of" : "Replaced",
            video.Path,
            chosen.Ranked.Item.Id
        );
        return outcome;
    }

    /// <returns>Results that fit well enough, best first; null if metadata isn't ready.</returns>
    private async Task<List<RankedSubtitle>?> SearchAsync(
        Video video,
        CancellationToken cancellationToken
    )
    {
        var request = BuildRequest(video);
        if (request == null)
        {
            return null;
        }

        return (
            await _downloader.SearchRankedAsync(request, cancellationToken).ConfigureAwait(false)
        )
            .Where(r => r.Score >= Config.MinMatchScore)
            .ToList();
    }

    private async Task<List<Candidate>> LoadCandidatesAsync(
        Video video,
        List<RankedSubtitle> ranked,
        int count,
        List<long>? reference,
        CancellationToken cancellationToken
    )
    {
        var candidates = new List<Candidate>();
        foreach (var ranked1 in ranked.Take(count))
        {
            var response = await _downloader
                .GetSubtitles(ranked1.Info.Id, cancellationToken)
                .ConfigureAwait(false);
            if (response.Stream == null)
            {
                continue;
            }

            using var ms = new MemoryStream();
            await response.Stream.CopyToAsync(ms, cancellationToken).ConfigureAwait(false);
            var isSrt = string.Equals(response.Format, "srt", StringComparison.OrdinalIgnoreCase);
            var text = isSrt ? Encoding.UTF8.GetString(ms.ToArray()) : null;
            SyncResult? sync = null;
            if (reference != null && text != null)
            {
                sync = SubtitleSync.Compare(SubtitleSync.ParseStartTimes(text), reference);
                _logger.LogInformation(
                    "Subs.ro: Candidate {Id} (score {Score}) for {Item}: {Sync:P0} of cues line up (chance {Baseline:P0}), scale {Scale:0.####}, offset {Offset} ms",
                    ranked1.Item.Id,
                    ranked1.Score,
                    video.Name,
                    sync.Score,
                    sync.Baseline,
                    sync.Scale,
                    sync.OffsetMs
                );
            }

            candidates.Add(new Candidate(ranked1, response.Format, ms.ToArray(), text, sync));
        }

        return candidates;
    }

    /// <returns>The candidate to save, or null when none is in sync and those are rejected.</returns>
    private Candidate? Choose(List<Candidate> candidates, List<long>? reference, Video video)
    {
        if (reference == null)
        {
            return candidates[0];
        }

        var synced = candidates
            .Where(c => c.Sync is { Matches: true })
            .OrderByDescending(c => c.Sync!.Score)
            .FirstOrDefault();
        if (synced != null || !Config.RejectOutOfSync)
        {
            return synced ?? candidates[0];
        }

        _logger.LogInformation(
            "Subs.ro: None of {Count} candidates for {Item} line up with the reference track; will retry later",
            candidates.Count,
            video.Path
        );
        return null;
    }

    /// <summary>
    /// Whether the candidate's timing gets corrected when saved. Only a comparison that passed
    /// (<see cref="SyncResult.Matches"/>) has an offset worth applying; one that didn't is just
    /// the best of bad guesses, e.g. a candidate kept with <c>RejectOutOfSync</c> off.
    /// </summary>
    private static bool NeedsTimingFix(Candidate candidate) =>
        candidate.Sync is { InSync: false, Matches: true }
        && candidate.Srt != null
        && Config.AutoFixSync;

    private async Task SaveAsync(Video video, Candidate chosen, CancellationToken cancellationToken)
    {
        var content = chosen.Content;
        if (NeedsTimingFix(chosen) && chosen.Sync is { } fix)
        {
            _logger.LogInformation(
                "Subs.ro: Correcting timing of subtitle {Id} by scale {Scale:0.####}, offset {Offset} ms",
                chosen.Ranked.Item.Id,
                fix.Scale,
                fix.OffsetMs
            );
            content = Encoding.UTF8.GetBytes(
                SubtitleSync.Apply(chosen.Srt!, fix.Scale, fix.OffsetMs)
            );
        }

        var replacing = HasExternalRomanian(video.Id);

        // Saving over an earlier one replaces it, as the file name only depends on the language
        await _subtitleManager
            .UploadSubtitle(
                video,
                new SubtitleResponse
                {
                    Format = chosen.Format,
                    Language = "ro",
                    Stream = new MemoryStream(content),
                }
            )
            .ConfigureAwait(false);

        // Saving doesn't rescan the item, so Jellyfin wouldn't list the new subtitle
        Refresh(video.Id);

        // Record it before waiting below, so a shutdown during the wait can't leave a saved
        // subtitle we know nothing about
        _state.Update(d => d.Added[video.Id] = chosen.Ranked.Item.Id);

        // Replacing keeps the stream layout; a new file shifts it. Waiting here also keeps a
        // playback reload from fetching subtitles out of the stale cache.
        if (!replacing)
        {
            await ClearSubtitleCacheAfterRescanAsync(video, true, cancellationToken)
                .ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Jellyfin caches extracted embedded subtitles by stream index and only checks the video
    /// file's size and date, so adding or removing an external subtitle shifts the indices and
    /// the cache then serves the wrong language (En-GB showing the track after it). The sync
    /// check fills that cache right before saving, so drop it once the rescan lists the new
    /// streams; it is extracted again on the next request. Jellyfin has no call to invalidate
    /// that cache, only <see cref="IPathManager.GetSubtitleFolderPath"/> to find it (checked
    /// against Jellyfin 10.11).
    /// </summary>
    /// <param name="video">The video.</param>
    /// <param name="externalExpected">Whether the rescan should list an external Romanian
    /// subtitle (one was saved) or none (it was removed). The stream count isn't watched
    /// instead, as it also changes when Jellyfin reads the file for other reasons.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    private async Task ClearSubtitleCacheAfterRescanAsync(
        Video video,
        bool externalExpected,
        CancellationToken cancellationToken
    )
    {
        try
        {
            for (var i = 0; i < 30 && HasExternalRomanian(video.Id) != externalExpected; i++)
            {
                await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken).ConfigureAwait(false);
            }

            foreach (var source in video.GetMediaSources(false))
            {
                // GetSubtitleFolderPath parses the id as a GUID
                if (!Guid.TryParse(source.Id, out _))
                {
                    continue;
                }

                var dir = _pathManager.GetSubtitleFolderPath(source.Id);
                if (Directory.Exists(dir))
                {
                    Directory.Delete(dir, true);
                    _logger.LogInformation(
                        "Subs.ro: Cleared cached subtitles of {Item} after its streams changed",
                        video.Name
                    );
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Shutting down; the cache is only a convenience, so let the caller record the save
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(
                ex,
                "Subs.ro: Could not clear cached subtitles of {Item}",
                video.Name
            );
        }
    }

    /// <summary>
    /// Whether an item is a movie or episode that still needs a Romanian subtitle.
    /// </summary>
    /// <param name="item">The item.</param>
    /// <returns>True if it needs one.</returns>
    public bool NeedsSubtitle(BaseItem item) =>
        item is Movie or Episode
        && !item.IsVirtualItem
        && !HasRomanianSubtitle(item)
        && !(Config.SkipIfRomanianAudio && HasRomanianAudio(item));

    private IEnumerable<Guid> FindItemsForFeed(FeedItem feedItem)
    {
        var byImdb = new Dictionary<string, string>
        {
            [MetadataProvider.Imdb.ToString()] = feedItem.ImdbId,
        };

        if (!feedItem.IsSeries)
        {
            return _libraryManager
                .GetItemList(
                    new InternalItemsQuery
                    {
                        IncludeItemTypes = [BaseItemKind.Movie],
                        HasAnyProviderId = byImdb,
                        Recursive = true,
                    }
                )
                .Where(NeedsSubtitle)
                .Select(i => i.Id);
        }

        var result = new List<Guid>();

        // Without a season every episode of the show would match; leave those to playback and
        // library scans rather than queue a whole series for one upload
        if (feedItem.Season == null)
        {
            _logger.LogInformation(
                "Subs.ro: Skipping feed upload {Title}: it names no season",
                feedItem.Title
            );
            return result;
        }

        var seriesList = _libraryManager.GetItemList(
            new InternalItemsQuery
            {
                IncludeItemTypes = [BaseItemKind.Series],
                HasAnyProviderId = byImdb,
                Recursive = true,
            }
        );
        foreach (var series in seriesList)
        {
            var episodes = _libraryManager.GetItemList(
                new InternalItemsQuery
                {
                    IncludeItemTypes = [BaseItemKind.Episode],
                    AncestorIds = [series.Id],
                    ParentIndexNumber = feedItem.Season,
                    IsVirtualItem = false,
                    Recursive = true,
                }
            );
            result.AddRange(episodes.Where(NeedsSubtitle).Select(e => e.Id));
        }

        return result;
    }

    /// <summary>
    /// Rescans items this plugin added a subtitle to that Jellyfin doesn't list yet, e.g. ones
    /// saved by a version that didn't rescan after saving.
    /// </summary>
    public void RefreshAddedItems()
    {
        var added = _state.Read(d => d.Added.Keys.ToList());
        foreach (var id in added)
        {
            if (_libraryManager.GetItemById(id) is { } item && !HasRomanianSubtitle(item))
            {
                _logger.LogInformation(
                    "Subs.ro: Rescanning {Item} to pick up its Romanian subtitle",
                    item.Name
                );
                Refresh(id);
            }
        }
    }

    /// <summary>
    /// Gets the stream index of the item's Romanian subtitle, once Jellyfin lists it.
    /// </summary>
    /// <param name="itemId">The item id.</param>
    /// <returns>The stream index, or null if there is none yet.</returns>
    public int? GetRomanianSubtitleIndex(Guid itemId) =>
        FindRomanianSubtitle(GetStreams(itemId))?.Index;

    /// <summary>
    /// Gets the item's streams as Jellyfin currently lists them.
    /// </summary>
    /// <param name="itemId">The item id.</param>
    /// <returns>The streams.</returns>
    public List<MediaStream> GetStreams(Guid itemId) =>
        _mediaSourceManager.GetMediaStreams(itemId).ToList();

    /// <summary>
    /// Finds a Romanian subtitle among streams.
    /// </summary>
    /// <param name="streams">The streams.</param>
    /// <returns>The first Romanian subtitle stream, or null.</returns>
    public static MediaStream? FindRomanianSubtitle(IEnumerable<MediaStream> streams) =>
        streams.FirstOrDefault(s => s.Type == MediaStreamType.Subtitle && IsRomanian(s));

    /// <summary>
    /// Whether Jellyfin has read the file: it then lists the video or audio stream. Before
    /// that an item has no streams, which says nothing about the subtitles in the file.
    /// </summary>
    /// <param name="streams">The item's streams.</param>
    /// <returns>True if the file's streams are known.</returns>
    public static bool HasMediaInfo(IEnumerable<MediaStream> streams) =>
        streams.Any(s => s.Type is MediaStreamType.Video or MediaStreamType.Audio);

    private bool HasExternalRomanian(Guid itemId) =>
        FindRomanianSubtitle(GetStreams(itemId).Where(s => s.IsExternal)) != null;

    /// <summary>
    /// Whether a language code means Romanian.
    /// </summary>
    /// <param name="language">The language code.</param>
    /// <returns>True for Romanian.</returns>
    public static bool IsRomanianCode(string? language) =>
        SubsRoLanguageExtensions.Parse(language) == SubsRoLanguage.Romanian;

    private void Refresh(Guid itemId) =>
        _providerManager.QueueRefresh(
            itemId,
            new MetadataRefreshOptions(new DirectoryService(_fileSystem)),
            RefreshPriority.High
        );

    private SubtitleSearchRequest? BuildRequest(Video video)
    {
        var request = new SubtitleSearchRequest
        {
            Language = "ron",
            TwoLetterISOLanguageName = "ro",
            MediaPath = video.Path,
            Name = video.Name,
            ProductionYear = video.ProductionYear,
            ProviderIds = video.ProviderIds,
            RuntimeTicks = video.RunTimeTicks,
            IsAutomated = true,
        };

        if (video is Episode episode)
        {
            if (episode.IndexNumber == null || episode.ParentIndexNumber == null)
            {
                return null;
            }

            request.ContentType = VideoContentType.Episode;
            request.SeriesName = episode.SeriesName;
            request.IndexNumber = episode.IndexNumber;
            request.IndexNumberEnd = episode.IndexNumberEnd;
            request.ParentIndexNumber = episode.ParentIndexNumber;
        }
        else
        {
            request.ContentType = VideoContentType.Movie;
        }

        return request;
    }

    private bool HasRomanianSubtitle(BaseItem item) =>
        _mediaSourceManager
            .GetMediaStreams(item.Id)
            .Any(s => s.Type == MediaStreamType.Subtitle && IsRomanian(s));

    private bool HasRomanianAudio(BaseItem item)
    {
        var audio = _mediaSourceManager
            .GetMediaStreams(item.Id)
            .Where(s => s.Type == MediaStreamType.Audio)
            .ToList();
        return audio.Count > 0 && audio.All(IsRomanian);
    }

    private static bool IsRomanian(MediaStream stream) =>
        IsRomanianCode(stream.Language)
        || (stream.Title?.Contains("romanian", StringComparison.OrdinalIgnoreCase) ?? false)
        || (stream.Title?.Contains("română", StringComparison.OrdinalIgnoreCase) ?? false);

    /// <summary>
    /// Gets cue start times of another text subtitle of the same file to check sync against,
    /// preferring English and external files (no need to read the video).
    /// </summary>
    private async Task<(List<long>? Cues, bool TimedOut)> GetReferenceCuesAsync(
        Video video,
        TimeSpan timeoutAfter,
        CancellationToken cancellationToken
    )
    {
        var streams = _mediaSourceManager
            .GetMediaStreams(video.Id)
            .Where(s =>
                s.Type == MediaStreamType.Subtitle && s.IsTextSubtitleStream && !IsRomanian(s)
            )
            .Where(s => s.IsExternal || Config.UseEmbeddedSyncReference)
            .OrderByDescending(s =>
                SubsRoLanguageExtensions.Parse(s.Language) == SubsRoLanguage.English
            )
            .ThenByDescending(s => s.IsExternal)
            .ThenBy(s => s.IsForced)
            .ThenBy(s => s.IsHearingImpaired)
            .ToList();

        // One time limit for all tracks: embedded tracks are extracted together, so if the
        // first one isn't ready in time, the others aren't either
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(timeoutAfter);
        foreach (var stream in streams)
        {
            try
            {
                using var subtitleStream = await _subtitleEncoder
                    .GetSubtitles(
                        video,
                        video.Id.ToString("N"),
                        stream.Index,
                        "srt",
                        0,
                        0,
                        true,
                        timeout.Token
                    )
                    .ConfigureAwait(false);
                using var reader = new StreamReader(subtitleStream);
                var cues = SubtitleSync.ParseStartTimes(
                    await reader.ReadToEndAsync(timeout.Token).ConfigureAwait(false)
                );
                if (cues.Count >= 10)
                {
                    _logger.LogInformation(
                        "Subs.ro: Using {Language} subtitle track {Index} ({Cues} cues) of {Item} as sync reference",
                        stream.Language ?? "unknown",
                        stream.Index,
                        cues.Count,
                        video.Name
                    );
                    return (cues, false);
                }
            }
            catch (Exception) when (timeout.IsCancellationRequested)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }

                _logger.LogInformation(
                    "Subs.ro: Reading subtitle tracks of {Item} took over {Seconds} s; skipping the sync check",
                    video.Name,
                    timeoutAfter.TotalSeconds
                );
                return (null, true);
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                _logger.LogWarning(
                    ex,
                    "Subs.ro: Could not read subtitle track {Index} of {Item} as sync reference",
                    stream.Index,
                    video.Path
                );
            }
        }

        _logger.LogInformation(
            "Subs.ro: No subtitle track to check sync against for {Item}; using best ranked",
            video.Name
        );
        return (null, false);
    }
}
