using Jellyfin.Plugin.SubsRo.Models;
using MediaBrowser.Model.Providers;

namespace Jellyfin.Plugin.SubsRo.Utilities;

internal static class ResultSelector
{
    /// <summary>
    /// Picks the results to hand to Jellyfin. The best one is marked as a perfect match when it
    /// scores at least <paramref name="minScore"/>. Jellyfin's automatic download takes the first
    /// result without looking at that mark and leaves "require a perfect match" to the provider,
    /// so when it is asked for perfect matches only the marked result is returned.
    /// </summary>
    /// <param name="ranked">The ranked results, best first.</param>
    /// <param name="minScore">The minimum score for a perfect match.</param>
    /// <param name="perfectMatchOnly">Whether Jellyfin only wants perfect matches.</param>
    /// <returns>The results to return.</returns>
    public static List<RemoteSubtitleInfo> Select(
        IReadOnlyList<RankedSubtitle> ranked,
        int minScore,
        bool perfectMatchOnly
    )
    {
        if (ranked.Count > 0 && ranked[0].Score >= minScore)
        {
            ranked[0].Info.IsHashMatch = true;
        }

        return ranked
            .Select(r => r.Info)
            .Where(info => !perfectMatchOnly || info.IsHashMatch == true)
            .ToList();
    }
}
