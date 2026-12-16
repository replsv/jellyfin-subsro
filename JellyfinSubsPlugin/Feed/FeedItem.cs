namespace Jellyfin.Plugin.SubsRo.Feed;

/// <summary>
/// A new or updated subtitle from the subs.ro RSS feed.
/// </summary>
/// <param name="SubtitleId">The subs.ro subtitle id.</param>
/// <param name="ImdbId">The IMDb id, with the "tt" prefix.</param>
/// <param name="IsSeries">Whether it came from the series feed.</param>
/// <param name="Season">The season, if the title names one ("Sezonul 7").</param>
/// <param name="Title">The title.</param>
/// <param name="Published">When it was published or updated.</param>
public record FeedItem(
    int SubtitleId,
    string ImdbId,
    bool IsSeries,
    int? Season,
    string Title,
    DateTimeOffset Published
);
