namespace Jellyfin.Plugin.SubsRo.Utilities;

/// <summary>
/// Where a release was ripped from, as named in file names and subtitle descriptions.
/// </summary>
public enum ReleaseSource
{
    /// <summary>A Blu-ray rip or remux.</summary>
    BluRay,

    /// <summary>A rip of a streaming service's video (WEBRip).</summary>
    WebRip,

    /// <summary>A direct download from a streaming service (WEB-DL).</summary>
    WebDl,

    /// <summary>A recording of a TV broadcast.</summary>
    Hdtv,

    /// <summary>A DVD rip.</summary>
    Dvd,

    /// <summary>An HD rip.</summary>
    HdRip,

    /// <summary>A recording made in a cinema, or a telesync.</summary>
    Cam,
}
