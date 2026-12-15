using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.SubsRo.Configuration;

/// <summary>
/// Plugin configuration for Subs.ro.
/// </summary>
public class PluginConfiguration : BasePluginConfiguration
{
    /// <summary>
    /// Gets or sets the API key for Subs.ro.
    /// </summary>
    public string ApiKey { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets a value indicating whether Romanian subtitles are added automatically
    /// (new subs.ro uploads, newly added media, playback and library scans). Off by default,
    /// since it spends API quota on its own.
    /// </summary>
    public bool EnableAutoDownload { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether starting playback of an item without a Romanian
    /// subtitle searches for one right away.
    /// </summary>
    public bool SearchOnPlayback { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether the player is reloaded at the same position when a
    /// Romanian subtitle is found during playback, so it shows up in the subtitle menu. It is
    /// selected only for users whose preferred subtitle language is Romanian.
    /// </summary>
    public bool ReloadPlaybackWithSubtitle { get; set; } = true;

    /// <summary>
    /// Gets or sets the minimum match score for the best result to be marked as a perfect match,
    /// which is what Jellyfin's own automatic subtitle download picks. Automatic Romanian
    /// subtitles use the same minimum.
    /// </summary>
    public int MinMatchScore { get; set; } = 20;

    /// <summary>
    /// Gets or sets a value indicating whether items with Romanian audio are skipped.
    /// </summary>
    public bool SkipIfRomanianAudio { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether candidates are compared against another subtitle
    /// track of the file (English preferred) to pick the one in sync.
    /// </summary>
    public bool EnableSyncCheck { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether embedded subtitle tracks may be extracted as a
    /// sync reference. Extraction reads the video file, which is slow on network storage.
    /// </summary>
    public bool UseEmbeddedSyncReference { get; set; } = true;

    /// <summary>
    /// Gets or sets how many top candidates are downloaded for the sync check.
    /// Each costs one API request unless already cached.
    /// </summary>
    public int SyncCandidates { get; set; } = 3;

    /// <summary>
    /// Gets or sets a value indicating whether a subtitle that is off by a constant delay or a
    /// frame rate difference is corrected before saving.
    /// </summary>
    public bool AutoFixSync { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether a subtitle with a sync reference that matches
    /// none of the candidates is skipped instead of saving the best ranked one.
    /// </summary>
    public bool RejectOutOfSync { get; set; } = true;

    /// <summary>
    /// Gets or sets how many days a library scan waits before searching again for an item that
    /// had no match. New uploads found in the RSS feed are always checked.
    /// </summary>
    public int RetryNoMatchDays { get; set; } = 7;

    /// <summary>
    /// Gets or sets a value indicating whether the library is scanned, at most once a day, when
    /// the feed check was too long ago to see every upload (e.g. after the server was off).
    /// Off by default, since that searches the whole library without anyone asking.
    /// </summary>
    public bool ScanWhenUploadsMissed { get; set; }
}
