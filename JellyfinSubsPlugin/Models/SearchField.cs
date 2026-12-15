namespace Jellyfin.Plugin.SubsRo.Models;

/// <summary>
/// The field a Subs.ro search looks a value up by.
/// </summary>
public enum SearchField
{
    /// <summary>An IMDb ID.</summary>
    ImdbId,

    /// <summary>A TMDb ID.</summary>
    TmdbId,

    /// <summary>A movie or series title.</summary>
    Title,

    /// <summary>A release name.</summary>
    Release,
}

/// <summary>
/// Extensions for <see cref="SearchField"/>.
/// </summary>
public static class SearchFieldExtensions
{
    /// <summary>
    /// Gets the name of the field in the Subs.ro API's search URL.
    /// </summary>
    /// <param name="field">The search field.</param>
    /// <returns>The API's name for the field.</returns>
    public static string ToApiValue(this SearchField field) =>
        field switch
        {
            SearchField.ImdbId => "imdbid",
            SearchField.TmdbId => "tmdbid",
            SearchField.Title => "title",
            SearchField.Release => "release",
            _ => throw new ArgumentOutOfRangeException(nameof(field), field, null),
        };

    /// <summary>
    /// Gets whether the field is an ID, which identifies a single movie or series exactly.
    /// </summary>
    /// <param name="field">The search field.</param>
    /// <returns>True for IMDb and TMDb IDs.</returns>
    public static bool IsId(this SearchField? field) =>
        field is SearchField.ImdbId or SearchField.TmdbId;
}
