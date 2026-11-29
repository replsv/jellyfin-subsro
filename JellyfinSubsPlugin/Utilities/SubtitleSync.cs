using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Jellyfin.Plugin.SubsRo.Utilities;

/// <summary>
/// Result of comparing a subtitle's timing with a reference track.
/// </summary>
/// <param name="Score">Fraction (0-1) of cues that line up with a reference cue after correction.</param>
/// <param name="Scale">Time scale that fixes a frame rate mismatch (1 = none).</param>
/// <param name="OffsetMs">Constant delay to add, in milliseconds.</param>
/// <param name="Baseline">Score of a deliberately wrong alignment, i.e. what chance alone gives.</param>
internal record SyncResult(double Score, double Scale, int OffsetMs, double Baseline = 0)
{
    /// <summary>
    /// Gets a value indicating whether the subtitle belongs to this video. Translators often
    /// re-split and re-time lines, so even a correct subtitle may only have half of its cue starts
    /// line up; a subtitle of another video gets about 10-25%.
    /// </summary>
    public bool Matches => Score >= SubtitleSync.MinScore && Score >= Baseline * 2;

    /// <summary>Gets a value indicating whether the subtitle already lines up without correction.</summary>
    public bool InSync => Scale == 1 && Math.Abs(OffsetMs) <= SubtitleSync.ToleranceMs;
}

/// <summary>
/// Checks whether a subtitle is in sync with another subtitle of the same video, e.g. the
/// embedded English track. Translations keep the original's cue timing, so cue start times of a
/// subtitle made for the same release line up. A subtitle for a different release is off by a
/// constant delay (different intro) or drifts (23.976 vs 25 fps); both can be corrected.
/// </summary>
internal static partial class SubtitleSync
{
    public const int ToleranceMs = 300;
    public const double MinScore = 0.35;
    private const int BaselineShiftMs = 37_000;
    private const int BucketMs = 100;
    private const int MaxShiftMs = 120_000;
    private const int MaxSampledCues = 400;

    // 1 first: a correction is only used when it is clearly better than none
    private static readonly double[] Scales =
    [
        1,
        25 / 23.976,
        23.976 / 25,
        24 / 23.976,
        23.976 / 24,
        25 / 24.0,
        24 / 25.0,
    ];

    /// <summary>
    /// Parses the start times (ms) of SRT cues, sorted.
    /// </summary>
    public static List<long> ParseStartTimes(string srt)
    {
        var starts = new List<long>();
        foreach (Match m in TimingRegex().Matches(srt))
        {
            starts.Add(ToMs(m, 1));
        }

        starts.Sort();
        return starts;
    }

    public static SyncResult Compare(List<long> candidate, List<long> reference)
    {
        if (candidate.Count < 10 || reference.Count < 10)
        {
            return new SyncResult(0, 1, 0);
        }

        var sample = Sample(candidate);
        SyncResult? best = null;
        foreach (var scale in Scales)
        {
            var offset = FindOffset(sample, reference, scale);
            var score = MatchFraction(sample, reference, scale, offset);
            // A correction must beat "no scale change" clearly, or noise picks random scales
            if (best == null || score > best.Score + (scale == 1 ? 0 : 0.1))
            {
                best = new SyncResult(score, scale, offset);
            }
        }

        // Chance level: how much lines up when shifted well away from the best alignment
        var baseline = Math.Max(
            MatchFraction(sample, reference, best!.Scale, best.OffsetMs + BaselineShiftMs),
            MatchFraction(sample, reference, best.Scale, best.OffsetMs - BaselineShiftMs)
        );
        return best with { Baseline = baseline };
    }

    /// <summary>
    /// Applies a sync correction to every timestamp of an SRT file.
    /// </summary>
    public static string Apply(string srt, double scale, int offsetMs)
    {
        return TimingRegex()
            .Replace(
                srt,
                m =>
                {
                    var start = Transform(ToMs(m, 1), scale, offsetMs);
                    var end = Transform(ToMs(m, 5), scale, offsetMs);
                    return $"{Format(start)} --> {Format(end)}";
                }
            );
    }

    private static List<long> Sample(List<long> cues)
    {
        if (cues.Count <= MaxSampledCues)
        {
            return cues;
        }

        var step = (double)cues.Count / MaxSampledCues;
        return Enumerable.Range(0, MaxSampledCues).Select(i => cues[(int)(i * step)]).ToList();
    }

    /// <summary>
    /// Every (candidate, reference) pair within the max shift votes for its difference;
    /// the true delay gets far more votes than random pairs.
    /// </summary>
    private static int FindOffset(List<long> candidate, List<long> reference, double scale)
    {
        var votes = new Dictionary<long, int>();
        foreach (var c in candidate)
        {
            var t = (long)(c * scale);
            var i = LowerBound(reference, t - MaxShiftMs);
            for (; i < reference.Count && reference[i] <= t + MaxShiftMs; i++)
            {
                var bucket = (long)Math.Round((reference[i] - t) / (double)BucketMs);
                votes[bucket] = votes.GetValueOrDefault(bucket) + 1;
            }
        }

        if (votes.Count == 0)
        {
            return 0;
        }

        // Neighbouring buckets belong to the same delay, so smooth before picking
        var bestBucket = votes
            .Keys.OrderByDescending(b =>
                votes.GetValueOrDefault(b - 1) + votes[b] + votes.GetValueOrDefault(b + 1)
            )
            .First();

        // Refine to the median difference near the winning bucket
        var diffs = new List<long>();
        foreach (var c in candidate)
        {
            var t = (long)(c * scale);
            var nearest = Nearest(reference, t + (bestBucket * BucketMs));
            if (Math.Abs(nearest - t - (bestBucket * BucketMs)) <= ToleranceMs)
            {
                diffs.Add(nearest - t);
            }
        }

        if (diffs.Count == 0)
        {
            return (int)(bestBucket * BucketMs);
        }

        diffs.Sort();
        return (int)diffs[diffs.Count / 2];
    }

    private static double MatchFraction(
        List<long> candidate,
        List<long> reference,
        double scale,
        int offsetMs
    )
    {
        var matched = candidate.Count(c =>
        {
            var t = Transform(c, scale, offsetMs);
            return Math.Abs(Nearest(reference, t) - t) <= ToleranceMs;
        });
        return (double)matched / candidate.Count;
    }

    private static long Transform(long ms, double scale, int offsetMs) =>
        Math.Max(0, (long)Math.Round(ms * scale) + offsetMs);

    private static long Nearest(List<long> sorted, long value)
    {
        var i = LowerBound(sorted, value);
        if (i == 0)
        {
            return sorted[0];
        }

        if (i == sorted.Count)
        {
            return sorted[^1];
        }

        return value - sorted[i - 1] <= sorted[i] - value ? sorted[i - 1] : sorted[i];
    }

    private static int LowerBound(List<long> sorted, long value)
    {
        int lo = 0,
            hi = sorted.Count;
        while (lo < hi)
        {
            var mid = (lo + hi) / 2;
            if (sorted[mid] < value)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid;
            }
        }

        return lo;
    }

    private static long ToMs(Match m, int group) =>
        (long.Parse(m.Groups[group].Value, CultureInfo.InvariantCulture) * 3_600_000)
        + (long.Parse(m.Groups[group + 1].Value, CultureInfo.InvariantCulture) * 60_000)
        + (long.Parse(m.Groups[group + 2].Value, CultureInfo.InvariantCulture) * 1000)
        + long.Parse(m.Groups[group + 3].Value.PadRight(3, '0'), CultureInfo.InvariantCulture);

    private static string Format(long ms)
    {
        var t = TimeSpan.FromMilliseconds(ms);
        return new StringBuilder()
            .Append(CultureInfo.InvariantCulture, $"{(int)t.TotalHours:00}:{t.Minutes:00}:")
            .Append(CultureInfo.InvariantCulture, $"{t.Seconds:00},{t.Milliseconds:000}")
            .ToString();
    }

    [GeneratedRegex(
        @"(\d{1,2}):(\d{2}):(\d{2})[,.](\d{1,3})\s*-->\s*(\d{1,2}):(\d{2}):(\d{2})[,.](\d{1,3})"
    )]
    private static partial Regex TimingRegex();
}
