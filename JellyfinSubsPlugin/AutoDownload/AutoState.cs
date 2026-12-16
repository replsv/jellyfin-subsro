using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.SubsRo.AutoDownload;

/// <summary>
/// Why an item is in the queue; lower values are processed first.
/// </summary>
public enum QueueReason
{
    /// <summary>Someone started playing the item.</summary>
    PlaybackStarted = -1,

    /// <summary>A matching subtitle was just uploaded to subs.ro.</summary>
    NewUpload = 0,

    /// <summary>The item was just added to the library.</summary>
    NewMedia = 1,

    /// <summary>Found by a library scan.</summary>
    LibraryScan = 2,
}

/// <summary>
/// An item waiting for a Romanian subtitle.
/// </summary>
public class QueueEntry
{
    /// <summary>Gets or sets the library item id.</summary>
    public Guid ItemId { get; set; }

    /// <summary>Gets or sets why it was queued.</summary>
    public QueueReason Reason { get; set; }

    /// <summary>Gets or sets the earliest time to process it.</summary>
    public DateTime NotBefore { get; set; }

    /// <summary>Gets or sets how many times processing failed.</summary>
    public int Attempts { get; set; }
}

/// <summary>
/// Persistent state of the automatic download, saved as JSON in the plugin's data folder so the
/// queue survives restarts.
/// </summary>
public class AutoStateData
{
    /// <summary>Gets or sets the queue.</summary>
    public List<QueueEntry> Queue { get; set; } = [];

    /// <summary>Gets or sets when each item last had no match.</summary>
    public Dictionary<Guid, DateTime> NoMatch { get; set; } = [];

    /// <summary>Gets or sets the subs.ro id of subtitles this plugin added, per item.</summary>
    public Dictionary<Guid, int> Added { get; set; } = [];

    /// <summary>Gets or sets the items whose subtitle was saved without the sync check, because the
    /// reference track wasn't ready in time; they are checked the next time they play.</summary>
    public HashSet<Guid> Unverified { get; set; } = [];

    /// <summary>Gets or sets when checking an unverified item last found nothing to compare
    /// against; it isn't tried again on playback until <c>RetryNoMatchDays</c> pass.</summary>
    public Dictionary<Guid, DateTime> VerifyTried { get; set; } = [];

    /// <summary>Gets or sets the publish date of the newest feed item already handled, before it
    /// was kept per feed; read once as the starting point of feeds without their own.</summary>
    public DateTimeOffset? FeedWatermark { get; set; }

    /// <summary>Gets or sets the publish date of the newest item already handled, per feed.</summary>
    public Dictionary<string, DateTimeOffset> FeedWatermarks { get; set; } = [];

    /// <summary>Gets or sets when a library scan last ran because feed uploads were missed.</summary>
    public DateTime? LastMissedUploadsScan { get; set; }

    /// <summary>Gets or sets when the feed was last read.</summary>
    public DateTime? LastFeedCheck { get; set; }

    /// <summary>Gets or sets until when the queue is paused because the API quota is used up.</summary>
    public DateTime? PausedUntil { get; set; }

    /// <summary>Gets or sets the last API quota message.</summary>
    public string? PauseReason { get; set; }
}

/// <summary>
/// Thread-safe access to <see cref="AutoStateData"/>.
/// </summary>
public sealed class AutoState
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly object _lock = new();
    private readonly ILogger<AutoState> _logger;
    private readonly SemaphoreSlim _signal = new(0);
    private AutoStateData? _data;

    /// <summary>
    /// Initializes a new instance of the <see cref="AutoState"/> class.
    /// </summary>
    /// <param name="logger">The logger.</param>
    public AutoState(ILogger<AutoState> logger)
    {
        _logger = logger;
    }

    private static string FilePath =>
        Path.Combine(
            SubsRoPlugin.Instance?.DataFolderPath
                ?? throw new InvalidOperationException("Plugin not loaded"),
            "auto-state.json"
        );

    /// <summary>
    /// Waits until something is queued or the timeout passes.
    /// </summary>
    /// <param name="timeout">The timeout.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A task.</returns>
    public Task WaitForWorkAsync(TimeSpan timeout, CancellationToken cancellationToken) =>
        _signal.WaitAsync(timeout, cancellationToken);

    /// <summary>
    /// Reads the state under the lock.
    /// </summary>
    /// <typeparam name="T">The result type.</typeparam>
    /// <param name="read">Reads from the state.</param>
    /// <returns>The result.</returns>
    public T Read<T>(Func<AutoStateData, T> read)
    {
        lock (_lock)
        {
            return read(Load());
        }
    }

    /// <summary>
    /// Changes the state under the lock and saves it.
    /// </summary>
    /// <param name="update">Changes the state.</param>
    public void Update(Action<AutoStateData> update)
    {
        lock (_lock)
        {
            update(Load());
            Save();
        }
    }

    /// <summary>
    /// Queues items, keeping the most urgent reason for items already queued.
    /// </summary>
    /// <param name="itemIds">The items.</param>
    /// <param name="reason">Why they are queued.</param>
    /// <param name="delay">How long to wait before processing.</param>
    /// <returns>How many were newly queued.</returns>
    public int Enqueue(IEnumerable<Guid> itemIds, QueueReason reason, TimeSpan delay = default)
    {
        var added = 0;
        var changed = false;
        Update(data =>
        {
            var queued = data.Queue.ToDictionary(e => e.ItemId);
            foreach (var id in itemIds)
            {
                if (queued.TryGetValue(id, out var existing))
                {
                    if (reason < existing.Reason)
                    {
                        existing.Reason = reason;
                        existing.NotBefore = DateTime.UtcNow + delay;
                        changed = true;
                    }

                    continue;
                }

                var entry = new QueueEntry
                {
                    ItemId = id,
                    Reason = reason,
                    NotBefore = DateTime.UtcNow + delay,
                };
                data.Queue.Add(entry);
                queued[id] = entry;
                added++;
            }
        });

        if (added > 0 || changed)
        {
            _signal.Release();
        }

        return added;
    }

    private AutoStateData Load()
    {
        if (_data != null)
        {
            return _data;
        }

        try
        {
            if (File.Exists(FilePath))
            {
                _data = JsonSerializer.Deserialize<AutoStateData>(
                    File.ReadAllText(FilePath),
                    JsonOptions
                );
            }
        }
        catch (Exception ex)
            when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            _logger.LogError(
                ex,
                "Subs.ro: Could not read {File}; starting with an empty queue",
                FilePath
            );
        }

        return _data ??= new AutoStateData();
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(_data, JsonOptions));
            File.Move(tmp, FilePath, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogError(ex, "Subs.ro: Could not save {File}", FilePath);
        }
    }
}
