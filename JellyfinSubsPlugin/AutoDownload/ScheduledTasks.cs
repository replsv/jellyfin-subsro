using MediaBrowser.Model.Tasks;

namespace Jellyfin.Plugin.SubsRo.AutoDownload;

/// <summary>
/// Reads the subs.ro feed of new uploads and queues library items they fit.
/// </summary>
public class CheckNewUploadsTask : IScheduledTask
{
    private readonly AutoSubtitleService _service;

    /// <summary>
    /// Initializes a new instance of the <see cref="CheckNewUploadsTask"/> class.
    /// </summary>
    /// <param name="service">The auto subtitle service.</param>
    public CheckNewUploadsTask(AutoSubtitleService service)
    {
        _service = service;
    }

    /// <inheritdoc />
    public string Name => "Check Subs.ro for new Romanian subtitles";

    /// <inheritdoc />
    public string Key => "SubsRoCheckNewUploads";

    /// <inheritdoc />
    public string Description =>
        "Reads the list of new uploads on subs.ro and adds Romanian subtitles to matching movies and episodes. Doesn't use API quota unless something matches.";

    /// <inheritdoc />
    public string Category => "Subs.ro";

    /// <inheritdoc />
    public async Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        if (SubsRoPlugin.Instance?.Configuration.EnableAutoDownload != true)
        {
            return;
        }

        await _service.CheckFeedAsync(cancellationToken).ConfigureAwait(false);
        progress.Report(100);
    }

    /// <inheritdoc />
    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers() =>
        [
            new TaskTriggerInfo
            {
                Type = TaskTriggerInfoType.IntervalTrigger,
                IntervalTicks = TimeSpan.FromHours(1).Ticks,
            },
        ];
}

/// <summary>
/// Queues every movie and episode in the library that has no Romanian subtitle.
/// </summary>
public class ScanLibraryTask : IScheduledTask
{
    private readonly AutoSubtitleService _service;

    /// <summary>
    /// Initializes a new instance of the <see cref="ScanLibraryTask"/> class.
    /// </summary>
    /// <param name="service">The auto subtitle service.</param>
    public ScanLibraryTask(AutoSubtitleService service)
    {
        _service = service;
    }

    /// <inheritdoc />
    public string Name => "Find missing Romanian subtitles (whole library)";

    /// <inheritdoc />
    public string Key => "SubsRoScanLibrary";

    /// <inheritdoc />
    public string Description =>
        "Searches subs.ro for every movie and episode without a Romanian subtitle. Uses an API request per movie or series plus one per subtitle downloaded, so a large library can take several days of quota; it pauses and continues on its own.";

    /// <inheritdoc />
    public string Category => "Subs.ro";

    /// <inheritdoc />
    public Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        _service.ScanLibrary();
        progress.Report(100);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers() => [];
}
