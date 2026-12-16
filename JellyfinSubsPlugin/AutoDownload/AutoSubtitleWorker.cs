using System.Collections.Concurrent;
using Jellyfin.Data.Enums;
using Jellyfin.Plugin.SubsRo.Exceptions;
using Jellyfin.Plugin.SubsRo.Utilities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Session;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.SubsRo.AutoDownload;

/// <summary>
/// Works through the queue in the background, one item at a time. When subs.ro refuses a request
/// because the quota is used up, the item stays queued and the worker pauses, then tries again
/// every hour (or when the API says) until requests go through again.
/// </summary>
public sealed class AutoSubtitleWorker : BackgroundService
{
    private static readonly TimeSpan IdlePoll = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan QuotaRetry = TimeSpan.FromHours(1);
    private static readonly TimeSpan NewMediaDelay = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan BetweenItems = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan PlaybackSyncBudget = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan StartupDelay = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan FeedCatchUpAge = TimeSpan.FromHours(1);
    private const int MaxAttempts = 5;

    private readonly AutoSubtitleService _service;
    private readonly AutoState _state;
    private readonly ILibraryManager _libraryManager;
    private readonly ISessionManager _sessionManager;
    private readonly IUserManager _userManager;

    // Items being searched right now, by the queue or on playback, so the two never work on the
    // same item at once
    private readonly ConcurrentDictionary<Guid, byte> _inFlight = new();
    private readonly CancellationTokenSource _stopping = new();
    private readonly ILogger<AutoSubtitleWorker> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="AutoSubtitleWorker"/> class.
    /// </summary>
    /// <param name="service">The auto subtitle service.</param>
    /// <param name="state">The queue state.</param>
    /// <param name="libraryManager">The library manager.</param>
    /// <param name="sessionManager">The session manager.</param>
    /// <param name="userManager">The user manager.</param>
    /// <param name="logger">The logger.</param>
    public AutoSubtitleWorker(
        AutoSubtitleService service,
        AutoState state,
        ILibraryManager libraryManager,
        ISessionManager sessionManager,
        IUserManager userManager,
        ILogger<AutoSubtitleWorker> logger
    )
    {
        _service = service;
        _state = state;
        _libraryManager = libraryManager;
        _sessionManager = sessionManager;
        _userManager = userManager;
        _logger = logger;
    }

    /// <inheritdoc />
    public override Task StartAsync(CancellationToken cancellationToken)
    {
        _libraryManager.ItemAdded += OnItemAdded;
        _sessionManager.PlaybackStart += OnPlaybackStart;
        return base.StartAsync(cancellationToken);
    }

    /// <inheritdoc />
    public override Task StopAsync(CancellationToken cancellationToken)
    {
        _libraryManager.ItemAdded -= OnItemAdded;
        _sessionManager.PlaybackStart -= OnPlaybackStart;
        _stopping.Cancel();
        return base.StopAsync(cancellationToken);
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Let the server finish starting, then catch up on uploads missed while it was off
        await Task.Delay(StartupDelay, stoppingToken).ConfigureAwait(false);
        try
        {
            _service.RefreshAddedItems();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Subs.ro: Rescanning items with added subtitles failed");
        }

        await CatchUpFeedAsync(stoppingToken).ConfigureAwait(false);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (!await ProcessNextAsync(stoppingToken).ConfigureAwait(false))
                {
                    await _state.WaitForWorkAsync(IdlePoll, stoppingToken).ConfigureAwait(false);
                }
                else
                {
                    await Task.Delay(BetweenItems, stoppingToken).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Subs.ro: Auto download worker error");
                await Task.Delay(IdlePoll, stoppingToken).ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// The scheduled feed check first runs an interval after startup, which can miss uploads
    /// that scrolled out of the feed while the server was off or asleep.
    /// </summary>
    private async Task CatchUpFeedAsync(CancellationToken cancellationToken)
    {
        var lastCheck = _state.Read(d => d.LastFeedCheck);
        if (
            SubsRoPlugin.Instance?.Configuration.EnableAutoDownload != true
            || DateTime.UtcNow - lastCheck < FeedCatchUpAge
        )
        {
            return;
        }

        try
        {
            await _service.CheckFeedAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Subs.ro: Feed check at startup failed");
        }
    }

    /// <returns>False when there was nothing to do.</returns>
    private async Task<bool> ProcessNextAsync(CancellationToken cancellationToken)
    {
        var config = SubsRoPlugin.Instance?.Configuration;
        if (config == null || !config.EnableAutoDownload || string.IsNullOrEmpty(config.ApiKey))
        {
            return false;
        }

        var now = DateTime.UtcNow;
        var entry = _state.Read(d =>
            d.PausedUntil > now
                ? null
                : d
                    .Queue.Where(e => e.NotBefore <= now && !_inFlight.ContainsKey(e.ItemId))
                    .OrderBy(e => e.Reason)
                    .ThenBy(e => e.NotBefore)
                    .FirstOrDefault()
        );
        if (entry == null || !_inFlight.TryAdd(entry.ItemId, 0))
        {
            return false;
        }

        try
        {
            var (_, paused) = await RunAsync(entry.ItemId, null, cancellationToken)
                .ConfigureAwait(false);
            return !paused;
        }
        finally
        {
            _inFlight.TryRemove(entry.ItemId, out _);
        }
    }

    /// <summary>
    /// Processes one item and records the outcome in the queue state.
    /// </summary>
    /// <returns>The result (null on error), and whether the quota ran out.</returns>
    private async Task<(ProcessResult? Result, bool QuotaPaused)> RunAsync(
        Guid itemId,
        TimeSpan? referenceTimeout,
        CancellationToken cancellationToken
    )
    {
        ProcessResult result;
        try
        {
            result = await _service
                .ProcessAsync(
                    itemId,
                    referenceTimeout ?? TimeSpan.FromMinutes(15),
                    cancellationToken
                )
                .ConfigureAwait(false);
        }
        catch (QuotaExceededException ex)
        {
            var wait = ex.RetryAfter is { } r && r > TimeSpan.Zero ? r : QuotaRetry;
            _state.Update(d =>
            {
                d.PausedUntil = DateTime.UtcNow + wait;
                d.PauseReason = ex.Message;
            });
            _logger.LogWarning(
                "Subs.ro: API quota used up ({Message}); pausing {Count} queued items until {Until}",
                ex.Message,
                _state.Read(d => d.Queue.Count),
                DateTime.Now + wait
            );
            return (null, true);
        }
        catch (InvalidApiKeyException ex)
        {
            // Every item would fail the same way, so stop until the key is fixed or the wait is up
            _state.Update(d =>
            {
                d.PausedUntil = DateTime.UtcNow + QuotaRetry;
                d.PauseReason = ex.Message;
            });
            _logger.LogWarning(
                "Subs.ro: {Message}; pausing {Count} queued items until {Until}",
                ex.Message,
                _state.Read(d => d.Queue.Count),
                DateTime.Now + QuotaRetry
            );
            return (null, true);
        }
        catch (ServiceUnavailableException ex)
        {
            _logger.LogWarning(
                "Subs.ro: {Message}; item {Id} is tried again later",
                ex.Message,
                itemId
            );
            Retry(itemId, TimeSpan.FromMinutes(30));
            return (null, false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Subs.ro: Failed to process item {Id}", itemId);
            Retry(itemId, TimeSpan.FromMinutes(30));
            return (null, false);
        }

        _state.Update(d =>
        {
            d.PausedUntil = null;
            d.PauseReason = null;
        });

        switch (result.Outcome)
        {
            case ProcessOutcome.NotReady:
                Retry(itemId, TimeSpan.FromHours(1));
                break;
            case ProcessOutcome.NoMatch:
                _state.Update(d =>
                {
                    d.Queue.RemoveAll(e => e.ItemId == itemId);
                    d.NoMatch[itemId] = DateTime.UtcNow;
                });
                break;
            default:
                _state.Update(d =>
                {
                    d.Queue.RemoveAll(e => e.ItemId == itemId);
                    d.NoMatch.Remove(itemId);
                });
                break;
        }

        return (result, false);
    }

    private void Retry(Guid itemId, TimeSpan baseDelay)
    {
        _state.Update(d =>
        {
            var entry = d.Queue.FirstOrDefault(e => e.ItemId == itemId);
            if (entry == null)
            {
                return;
            }

            entry.Attempts++;
            if (entry.Attempts >= MaxAttempts)
            {
                d.Queue.Remove(entry);
                d.NoMatch[itemId] = DateTime.UtcNow;
            }
            else
            {
                entry.NotBefore = DateTime.UtcNow + (baseDelay * entry.Attempts);
            }
        });
    }

    private void OnItemAdded(object? sender, ItemChangeEventArgs e)
    {
        if (
            SubsRoPlugin.Instance?.Configuration.EnableAutoDownload != true
            || e.Item.GetBaseItemKind() is not (BaseItemKind.Movie or BaseItemKind.Episode)
            || e.Item.IsVirtualItem
        )
        {
            return;
        }

        // Wait for metadata (IMDb id, episode numbers) and media info before searching
        _state.Enqueue([e.Item.Id], QueueReason.NewMedia, NewMediaDelay);
    }

    private void OnPlaybackStart(object? sender, PlaybackProgressEventArgs e)
    {
        var config = SubsRoPlugin.Instance?.Configuration;
        if (
            config?.EnableAutoDownload != true
            || string.IsNullOrEmpty(config.ApiKey)
            || e.Item == null
            || e.Session == null
        )
        {
            return;
        }

        var retryAfter = TimeSpan.FromDays(config.RetryNoMatchDays);

        // A subtitle saved before its reference track was ready gets checked now: playback
        // makes Jellyfin extract the embedded tracks anyway. One that found nothing to compare
        // waits as long as an item with no match.
        if (_state.Read(d => d.Unverified.Contains(e.Item.Id)))
        {
            if (
                !_state.Read(d =>
                    d.VerifyTried.TryGetValue(e.Item.Id, out var at)
                    && DateTime.UtcNow - at < retryAfter
                ) && _inFlight.TryAdd(e.Item.Id, 0)
            )
            {
                _ = VerifyOnPlaybackAsync(e.Session.Id, e.Item.Id, e.Item.Name);
            }

            return;
        }

        // Don't search again on every play for something subs.ro didn't have; a feed upload
        // for it or the retry interval clears that
        if (
            !config.SearchOnPlayback
            || !_service.NeedsSubtitle(e.Item)
            || _state.Read(d =>
                d.NoMatch.TryGetValue(e.Item.Id, out var at) && DateTime.UtcNow - at < retryAfter
            )
            || !_inFlight.TryAdd(e.Item.Id, 0)
        )
        {
            return;
        }

        _logger.LogInformation(
            "Subs.ro: {Item} started playing without a Romanian subtitle; searching now",
            e.Item.Name
        );
        _ = HandlePlaybackAsync(e.Session.Id, e.Item.Id, e.Item.Name);
    }

    /// <summary>
    /// Searches right away, outside the queue, so the subtitle can be used while still
    /// watching; then reloads the player with it selected.
    /// </summary>
    private async Task HandlePlaybackAsync(string sessionId, Guid itemId, string name)
    {
        var cancellationToken = _stopping.Token;
        try
        {
            if (_state.Read(d => d.PausedUntil > DateTime.UtcNow))
            {
                _logger.LogInformation(
                    "Subs.ro: API quota used up; {Item} will be searched when it's available",
                    name
                );
                _state.Enqueue([itemId], QueueReason.PlaybackStarted);
                return;
            }

            // Stream numbers change when the subtitle is added; keep the old ones to translate
            var before = _service.GetStreams(itemId);
            // Don't keep the viewer waiting for the sync check: if the reference track isn't
            // ready right away, save the best match now and check it in the background
            var (result, paused) = await RunAsync(itemId, PlaybackSyncBudget, cancellationToken)
                .ConfigureAwait(false);
            if (paused)
            {
                _state.Enqueue([itemId], QueueReason.PlaybackStarted);
            }
            else if (result?.Outcome == ProcessOutcome.Added)
            {
                await ApplyToSessionAsync(sessionId, itemId, name, before, cancellationToken)
                    .ConfigureAwait(false);
                if (result.NeedsVerify)
                {
                    await VerifyDuringPlaybackAsync(sessionId, itemId, name, cancellationToken)
                        .ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // server stopping
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Subs.ro: Searching on playback failed for {Item}", name);
        }
        finally
        {
            _inFlight.TryRemove(itemId, out _);
        }
    }

    private async Task VerifyOnPlaybackAsync(string sessionId, Guid itemId, string name)
    {
        var cancellationToken = _stopping.Token;
        try
        {
            _logger.LogInformation(
                "Subs.ro: {Item} started playing; checking the sync of its Romanian subtitle",
                name
            );
            await VerifyDuringPlaybackAsync(sessionId, itemId, name, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // server stopping
        }
        catch (QuotaExceededException ex)
        {
            _logger.LogInformation(
                "Subs.ro: API quota used up ({Message}); {Item} is checked the next time it plays",
                ex.Message,
                name
            );
        }
        catch (Exception ex) when (ex is InvalidApiKeyException or ServiceUnavailableException)
        {
            _logger.LogWarning(
                "Subs.ro: {Message}; {Item} is checked the next time it plays",
                ex.Message,
                name
            );
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Subs.ro: Checking sync on playback failed for {Item}", name);
        }
        finally
        {
            _inFlight.TryRemove(itemId, out _);
        }
    }

    private async Task ApplyToSessionAsync(
        string sessionId,
        Guid itemId,
        string name,
        List<MediaStream> before,
        CancellationToken cancellationToken
    )
    {
        // The rescan after saving runs in the background; wait until Jellyfin lists the subtitle
        List<MediaStream> after = before;
        MediaStream? romanian = null;
        for (var i = 0; i < 30 && romanian == null; i++)
        {
            await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken).ConfigureAwait(false);
            after = _service.GetStreams(itemId);
            romanian = AutoSubtitleService.FindRomanianSubtitle(
                StreamIndexMap.Added(before, after)
            );
        }

        var session = _sessionManager.Sessions.FirstOrDefault(s => s.Id == sessionId);
        if (romanian == null || session?.NowPlayingItem?.Id != itemId)
        {
            _logger.LogInformation(
                "Subs.ro: {Item} is no longer playing; the Romanian subtitle is there next time",
                name
            );
            return;
        }

        if (SubsRoPlugin.Instance?.Configuration.ReloadPlaybackWithSubtitle != true)
        {
            _logger.LogInformation(
                "Subs.ro: Reloading is turned off; telling {Client} the subtitle was added",
                session.Client
            );
            await SendAddedMessageAsync(session.Id, cancellationToken).ConfigureAwait(false);
            return;
        }

        // Right after a server restart a client can take a few seconds to register as
        // remote-controllable again
        for (var i = 0; i < 10 && !session.SupportsRemoteControl; i++)
        {
            await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken).ConfigureAwait(false);
            session = _sessionManager.Sessions.FirstOrDefault(s => s.Id == sessionId);
            if (session?.NowPlayingItem?.Id != itemId)
            {
                _logger.LogInformation(
                    "Subs.ro: {Item} is no longer playing; the Romanian subtitle is there next time",
                    name
                );
                return;
            }
        }

        if (!session.SupportsRemoteControl)
        {
            _logger.LogInformation(
                "Subs.ro: {Client} doesn't report remote control support; trying to reload anyway",
                session.Client
            );
        }

        // Switch to Romanian only for users who prefer it; otherwise keep what's selected and
        // reload just so Romanian shows up in the subtitle menu
        var preferred = _userManager.GetUserById(session.UserId)?.SubtitleLanguagePreference;
        var selectRomanian = AutoSubtitleService.IsRomanianCode(preferred);
        var subtitleIndex = selectRomanian
            ? romanian.Index
            : StreamIndexMap.Map(before, after, session.PlayState?.SubtitleStreamIndex);
        var audioIndex = StreamIndexMap.Map(before, after, session.PlayState?.AudioStreamIndex);

        _logger.LogInformation(
            "Subs.ro: Reloading {Item} on {Client} {Choice} (subtitle stream {Old} -> {New})",
            name,
            session.Client,
            selectRomanian ? "with the Romanian subtitle" : "keeping the current subtitle",
            session.PlayState?.SubtitleStreamIndex,
            subtitleIndex
        );
        await ReloadAsync(session, itemId, name, audioIndex, subtitleIndex, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// After the background sync check changed the subtitle, reloads the player if the Romanian
    /// subtitle is the one on screen; otherwise there's nothing to interrupt.
    /// </summary>
    private async Task VerifyDuringPlaybackAsync(
        string sessionId,
        Guid itemId,
        string name,
        CancellationToken cancellationToken
    )
    {
        var before = _service.GetStreams(itemId);
        var romanianBefore = AutoSubtitleService.FindRomanianSubtitle(before)?.Index;
        var outcome = await _service.VerifyAsync(itemId, cancellationToken).ConfigureAwait(false);
        if (outcome == VerifyOutcome.Unchanged)
        {
            return;
        }

        var session = _sessionManager.Sessions.FirstOrDefault(s => s.Id == sessionId);
        if (
            session?.NowPlayingItem?.Id != itemId
            || romanianBefore == null
            || session.PlayState?.SubtitleStreamIndex != romanianBefore
        )
        {
            return;
        }

        // A removed subtitle renumbers the streams again; wait for the rescan
        var after = before;
        for (var i = 0; i < 30 && outcome == VerifyOutcome.Removed; i++)
        {
            await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken).ConfigureAwait(false);
            after = _service.GetStreams(itemId);
            if (AutoSubtitleService.FindRomanianSubtitle(after) == null)
            {
                break;
            }
        }

        await ReloadAsync(
                session,
                itemId,
                name,
                StreamIndexMap.Map(before, after, session.PlayState.AudioStreamIndex),
                outcome == VerifyOutcome.Removed ? -1 : romanianBefore,
                cancellationToken
            )
            .ConfigureAwait(false);
    }

    private async Task ReloadAsync(
        SessionInfo session,
        Guid itemId,
        string name,
        int? audioIndex,
        int? subtitleIndex,
        CancellationToken cancellationToken
    )
    {
        try
        {
            await _sessionManager
                .SendPlayCommand(
                    null!,
                    session.Id,
                    new PlayRequest
                    {
                        ItemIds = [itemId],
                        StartPositionTicks = session.PlayState?.PositionTicks,
                        PlayCommand = PlayCommand.PlayNow,
                        MediaSourceId = session.PlayState?.MediaSourceId,
                        AudioStreamIndex = audioIndex,
                        SubtitleStreamIndex = subtitleIndex,
                        ControllingUserId = session.UserId,
                    },
                    cancellationToken
                )
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(
                "Subs.ro: Could not reload {Item} on {Client} ({Error}); showing a message instead",
                name,
                session.Client,
                ex.Message
            );
            await SendAddedMessageAsync(session.Id, cancellationToken).ConfigureAwait(false);
        }
    }

    private Task SendAddedMessageAsync(string sessionId, CancellationToken cancellationToken) =>
        _sessionManager.SendMessageCommand(
            null!,
            sessionId,
            new MessageCommand
            {
                Header = "Romanian subtitle added",
                Text = "Restart playback or reopen the subtitle menu to use it.",
                TimeoutMs = 10000,
            },
            cancellationToken
        );
}
