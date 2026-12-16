using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.SubsRo.Feed;

/// <summary>
/// Reads the subs.ro RSS feeds of the latest uploads. The API has no way to list new
/// subtitles, and the feeds don't count against the API quota. Each feed only holds the
/// latest 20 items, so it must be read every hour or two to not miss uploads.
/// </summary>
public sealed partial class SubsRoFeed
{
    private static readonly XNamespace Media = "http://search.yahoo.com/mrss/";

    private static readonly (string Name, string Url, bool IsSeries)[] Feeds =
    [
        ("movies", "https://subs.ro/rss/subtitrari/filme", false),
        ("series", "https://subs.ro/rss/subtitrari/seriale", true),
    ];

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<SubsRoFeed> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="SubsRoFeed"/> class.
    /// </summary>
    /// <param name="httpClientFactory">The HTTP client factory.</param>
    /// <param name="logger">The logger.</param>
    public SubsRoFeed(IHttpClientFactory httpClientFactory, ILogger<SubsRoFeed> logger)
    {
        _httpClientFactory = httpClientFactory;
        _logger = logger;
    }

    /// <summary>
    /// Reads all feeds.
    /// </summary>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>Every feed, with null items for one that failed.</returns>
    public async Task<List<FeedRead>> ReadAsync(CancellationToken cancellationToken)
    {
        var result = new List<FeedRead>();
        using var httpClient = _httpClientFactory.CreateClient("SubsRo");
        foreach (var (name, url, isSeries) in Feeds)
        {
            try
            {
                var xml = await httpClient
                    .GetStringAsync(url, cancellationToken)
                    .ConfigureAwait(false);
                result.Add(new FeedRead(name, Parse(xml, isSeries)));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Subs.ro: Could not read feed {Url}", url);
                result.Add(new FeedRead(name, null));
            }
        }

        return result;
    }

    internal static List<FeedItem> Parse(string xml, bool isSeries)
    {
        var items = new List<FeedItem>();
        foreach (var item in XDocument.Parse(xml).Descendants("item"))
        {
            var link = (string?)item.Element("link") ?? string.Empty;
            var idMatch = TrailingIdRegex().Match(link);
            var imdb = ((string?)item.Element(Media + "imdbid"))?.Trim();
            var published = (string?)item.Element("pubDate");
            if (
                !idMatch.Success
                || string.IsNullOrEmpty(imdb)
                || !DateTimeOffset.TryParse(
                    published,
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.None,
                    out var date
                )
            )
            {
                continue;
            }

            var title = (string?)item.Element("title") ?? string.Empty;
            var season = SeasonRegex().Match(title);
            items.Add(
                new FeedItem(
                    int.Parse(idMatch.Groups[1].Value, CultureInfo.InvariantCulture),
                    imdb.StartsWith("tt", StringComparison.OrdinalIgnoreCase)
                        ? imdb
                        : "tt" + imdb.PadLeft(7, '0'),
                    isSeries,
                    season.Success
                        ? int.Parse(season.Groups[1].Value, CultureInfo.InvariantCulture)
                        : null,
                    title,
                    date
                )
            );
        }

        return items.OrderByDescending(i => i.Published).ToList();
    }

    [GeneratedRegex(@"/(\d+)/?$")]
    private static partial Regex TrailingIdRegex();

    [GeneratedRegex(@"Sezonul\s+(\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex SeasonRegex();
}
