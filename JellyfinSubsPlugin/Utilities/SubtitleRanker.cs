using System.Text.RegularExpressions;
using Jellyfin.Plugin.SubsRo.Models;

namespace Jellyfin.Plugin.SubsRo.Utilities;

/// <summary>
/// Ranks how well a subs.ro result fits a local media file, using only the search result's
/// metadata (no download). Higher is better; a negative score means it cannot fit.
/// </summary>
internal static partial class SubtitleRanker
{
    /// <summary>Score for a result that passed the basic title/season filters.</summary>
    public const int BaseScore = 20;

    private static readonly (ReleaseSource Source, Regex Pattern)[] Sources =
    [
        (ReleaseSource.BluRay, SourceBluRayRegex()),
        (ReleaseSource.WebRip, SourceWebRipRegex()),
        (ReleaseSource.WebDl, SourceWebDlRegex()),
        (ReleaseSource.Hdtv, SourceHdtvRegex()),
        (ReleaseSource.Dvd, SourceDvdRegex()),
        (ReleaseSource.HdRip, SourceHdRipRegex()),
        (ReleaseSource.Cam, SourceCamRegex()),
    ];

    public static int GetScore(
        SubtitleItem item,
        string? mediaFileName,
        int? year,
        int? season,
        int? episode
    )
    {
        var text = $"{item.Title} {item.Description}";
        var score = BaseScore;

        if (
            season.HasValue
            && episode.HasValue
            && !CoversEpisode(text, season.Value, episode.Value)
        )
        {
            return -100;
        }

        if (!string.IsNullOrEmpty(mediaFileName))
        {
            // Descriptions often list several releases ("pentru BluRay & WEB-DL")
            var subSources = DetectSources(text);
            if (DetectSource(mediaFileName) is { } mediaSource)
            {
                if (subSources.Contains(mediaSource))
                {
                    score += 35;
                }
                else if (subSources.Count > 0)
                {
                    score -= 10;
                }
            }

            var group = ReleaseGroup(mediaFileName);
            if (
                group != null
                && Regex.IsMatch(text, $@"\b{Regex.Escape(group)}\b", RegexOptions.IgnoreCase)
            )
            {
                score += 20;
            }

            var resolution = ResolutionRegex().Match(mediaFileName);
            if (
                resolution.Success
                && text.Contains(resolution.Value, StringComparison.OrdinalIgnoreCase)
            )
            {
                score += 5;
            }
        }

        // Movie remakes share titles, so the year tells them apart. Callers only pass a year
        // for movies found by a loose search: a lookup by IMDb or TMDb ID already returns the right
        // movie, and a series spans several years while subs.ro keeps its first-air year, so
        // a series archive found for a movie request is skipped too. A wrong year only lowers
        // the score; subs.ro's year is sometimes simply off.
        if (year.HasValue && item.Year.HasValue && item.Type != SubtitleType.Series)
        {
            var diff = Math.Abs(year.Value - item.Year.Value);
            score +=
                diff == 0 ? 10
                : diff == 1 ? 0
                : -15;
        }

        if (text.Contains("complet", StringComparison.OrdinalIgnoreCase))
        {
            score += 5;
        }

        return score;
    }

    /// <summary>
    /// Checks the description for episode ranges ("ep. 1-2", "Episoadele 1-2") and missing
    /// episodes ("Lipseste S09E04") so packs that don't contain the episode are skipped.
    /// </summary>
    internal static bool CoversEpisode(string text, int season, int episode)
    {
        foreach (Match missing in MissingEpisodeRegex().Matches(text))
        {
            if (
                int.Parse(missing.Groups[1].Value) == season
                && int.Parse(missing.Groups[2].Value) == episode
            )
            {
                return false;
            }
        }

        // "NOU! Episodul 3. Sezonul 2, ep. 1-3" names the newest episode and the whole range,
        // so the pack covers the episode if any mention includes it
        var ranges = EpisodeRangeRegex().Matches(text);
        if (ranges.Count == 0)
        {
            return true;
        }

        foreach (Match range in ranges)
        {
            var from = int.Parse(range.Groups[1].Value);
            var to = range.Groups[2].Success ? int.Parse(range.Groups[2].Value) : from;
            if (episode >= from && episode <= to)
            {
                return true;
            }
        }

        return false;
    }

    internal static List<ReleaseSource> DetectSources(string text) =>
        Sources.Where(s => s.Pattern.IsMatch(text)).Select(s => s.Source).ToList();

    internal static ReleaseSource? DetectSource(string text)
    {
        foreach (var (source, pattern) in Sources)
        {
            if (pattern.IsMatch(text))
            {
                return source;
            }
        }

        return null;
    }

    /// <summary>
    /// Release group is the token after the last dash, e.g. "Movie.2024.1080p.WEB-DL-FLUX" -> FLUX.
    /// A dash in a title ("Ant-Man", "Spider-Man") is not a group, so the name must also carry
    /// release tags (resolution, source or codec).
    /// </summary>
    internal static string? ReleaseGroup(string mediaFileName)
    {
        var match = ReleaseGroupRegex().Match(mediaFileName);
        if (!match.Success)
        {
            return null;
        }

        if (
            !ResolutionRegex().IsMatch(mediaFileName)
            && DetectSource(mediaFileName) == null
            && !CodecRegex().IsMatch(mediaFileName)
        )
        {
            return null;
        }

        // "WEB-DL" at the end is the source, not a group
        var group = match.Groups[2].Value;
        var withPrevious = $"{match.Groups[1].Value}-{group}";
        return group.Length >= 2 && DetectSource(withPrevious) == null ? group : null;
    }

    [GeneratedRegex(@"blu-?ray|b[dr]rip|bdremux|\bremux\b|\bbd\b", RegexOptions.IgnoreCase)]
    private static partial Regex SourceBluRayRegex();

    [GeneratedRegex(@"web-?rip", RegexOptions.IgnoreCase)]
    private static partial Regex SourceWebRipRegex();

    [GeneratedRegex(@"web-?dl|\bweb\b|\b(amzn|nf|dsnp|hmax|atvp)\b", RegexOptions.IgnoreCase)]
    private static partial Regex SourceWebDlRegex();

    [GeneratedRegex(@"hdtv|\bpdtv\b", RegexOptions.IgnoreCase)]
    private static partial Regex SourceHdtvRegex();

    [GeneratedRegex(@"dvd-?rip|\bdvd\b|dvd-?r\b", RegexOptions.IgnoreCase)]
    private static partial Regex SourceDvdRegex();

    [GeneratedRegex(@"hd-?rip", RegexOptions.IgnoreCase)]
    private static partial Regex SourceHdRipRegex();

    [GeneratedRegex(@"\bcam(rip)?\b|\bts\b|telesync|\bhdts\b", RegexOptions.IgnoreCase)]
    private static partial Regex SourceCamRegex();

    [GeneratedRegex(@"\b(x264|x265|h\.?264|h\.?265|hevc|avc|xvid|divx)\b", RegexOptions.IgnoreCase)]
    private static partial Regex CodecRegex();

    [GeneratedRegex(@"\b(2160p|1080p|720p|480p)\b", RegexOptions.IgnoreCase)]
    private static partial Regex ResolutionRegex();

    [GeneratedRegex(@"([A-Za-z0-9]*)-([A-Za-z0-9]+)(\[[^\]]*\])?$")]
    private static partial Regex ReleaseGroupRegex();

    [GeneratedRegex(@"lipse[sș]te\s+S(\d+)E(\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex MissingEpisodeRegex();

    [GeneratedRegex(
        @"(?:\bep\.?|\bepisodul|\bepisoadele)\s*(\d+)(?:\s*-\s*(\d+))?",
        RegexOptions.IgnoreCase
    )]
    private static partial Regex EpisodeRangeRegex();
}
