namespace Jellyfin.Plugin.SubsRo.Feed;

/// <summary>
/// One feed as read by <see cref="SubsRoFeed.ReadAsync"/>.
/// </summary>
/// <param name="Name">The feed's name, stable across versions (<c>movies</c>, <c>series</c>).</param>
/// <param name="Items">The items, newest first, or null if the feed could not be read.</param>
public record FeedRead(string Name, List<FeedItem>? Items);
