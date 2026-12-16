using MediaBrowser.Model.Entities;

namespace Jellyfin.Plugin.SubsRo.Utilities;

/// <summary>
/// Adding an external subtitle renumbers an item's streams (external files come first), so a
/// stream index a player is using must be translated to the new numbering.
/// </summary>
internal static class StreamIndexMap
{
    /// <summary>
    /// Maps a stream index from the numbering before a subtitle was added to the one after.
    /// </summary>
    /// <param name="before">The streams before.</param>
    /// <param name="after">The streams after.</param>
    /// <param name="oldIndex">The index before; -1 means off.</param>
    /// <returns>The index after, or null if the stream can't be found.</returns>
    public static int? Map(
        IReadOnlyList<MediaStream> before,
        IReadOnlyList<MediaStream> after,
        int? oldIndex
    )
    {
        if (oldIndex is null or < 0)
        {
            return oldIndex;
        }

        var old = before.FirstOrDefault(s => s.Index == oldIndex);
        if (old == null)
        {
            return null;
        }

        // Streams that existed before keep their relative order
        var kept = after
            .Where(a => before.Any(b => SameStream(a, b)))
            .OrderBy(s => s.Index)
            .ToList();
        var position = before.OrderBy(s => s.Index).ToList().IndexOf(old);
        if (kept.Count == before.Count && SameStream(kept[position], old))
        {
            return kept[position].Index;
        }

        return after.FirstOrDefault(a => SameStream(a, old))?.Index;
    }

    /// <summary>
    /// Gets the streams that are new after the change.
    /// </summary>
    /// <param name="before">The streams before.</param>
    /// <param name="after">The streams after.</param>
    /// <returns>The added streams.</returns>
    public static IEnumerable<MediaStream> Added(
        IReadOnlyList<MediaStream> before,
        IReadOnlyList<MediaStream> after
    ) => after.Where(a => !before.Any(b => SameStream(a, b)));

    private static bool SameStream(MediaStream a, MediaStream b) =>
        a.Type == b.Type
        && a.IsExternal == b.IsExternal
        && string.Equals(a.Path, b.Path, StringComparison.Ordinal)
        && string.Equals(a.Codec, b.Codec, StringComparison.OrdinalIgnoreCase)
        && string.Equals(a.Language, b.Language, StringComparison.OrdinalIgnoreCase)
        && string.Equals(a.Title, b.Title, StringComparison.Ordinal)
        && a.IsForced == b.IsForced;
}
