namespace Jellyfin.Plugin.SubsRo.Models;

/// <summary>
/// The languages the Subs.ro API knows: ro, en, ita, fra, ger, ung, gre, por, spa and alt.
/// </summary>
public enum SubsRoLanguage
{
    /// <summary>Romanian.</summary>
    Romanian,

    /// <summary>English.</summary>
    English,

    /// <summary>Italian.</summary>
    Italian,

    /// <summary>French.</summary>
    French,

    /// <summary>German.</summary>
    German,

    /// <summary>Hungarian.</summary>
    Hungarian,

    /// <summary>Greek.</summary>
    Greek,

    /// <summary>Portuguese.</summary>
    Portuguese,

    /// <summary>Spanish.</summary>
    Spanish,

    /// <summary>Any other language.</summary>
    Other,
}

/// <summary>
/// Conversions between <see cref="SubsRoLanguage"/> and the codes the API and Jellyfin use.
/// </summary>
/// <remarks>
/// Jellyfin's codes come from its iso6392.txt: the three-letter name it reports for a language
/// is the first column, e.g. <c>ron</c> for Romanian (<c>rum</c> is the older alias and
/// <c>rom</c> is Romany, a different language).
/// </remarks>
public static class SubsRoLanguageExtensions
{
    private static readonly Dictionary<SubsRoLanguage, string> ApiCodes = new()
    {
        [SubsRoLanguage.Romanian] = "ro",
        [SubsRoLanguage.English] = "en",
        [SubsRoLanguage.Italian] = "ita",
        [SubsRoLanguage.French] = "fra",
        [SubsRoLanguage.German] = "ger",
        [SubsRoLanguage.Hungarian] = "ung",
        [SubsRoLanguage.Greek] = "gre",
        [SubsRoLanguage.Portuguese] = "por",
        [SubsRoLanguage.Spanish] = "spa",
        [SubsRoLanguage.Other] = "alt",
    };

    // Every code we accept for a language: the API's, ISO 639-1 and both ISO 639-2 forms.
    private static readonly Dictionary<string, SubsRoLanguage> Codes = new(
        StringComparer.OrdinalIgnoreCase
    )
    {
        ["ro"] = SubsRoLanguage.Romanian,
        ["ron"] = SubsRoLanguage.Romanian,
        ["rum"] = SubsRoLanguage.Romanian,
        ["en"] = SubsRoLanguage.English,
        ["eng"] = SubsRoLanguage.English,
        ["it"] = SubsRoLanguage.Italian,
        ["ita"] = SubsRoLanguage.Italian,
        ["fr"] = SubsRoLanguage.French,
        ["fra"] = SubsRoLanguage.French,
        ["fre"] = SubsRoLanguage.French,
        ["de"] = SubsRoLanguage.German,
        ["deu"] = SubsRoLanguage.German,
        ["ger"] = SubsRoLanguage.German,
        ["hu"] = SubsRoLanguage.Hungarian,
        ["hun"] = SubsRoLanguage.Hungarian,
        ["ung"] = SubsRoLanguage.Hungarian,
        ["el"] = SubsRoLanguage.Greek,
        ["ell"] = SubsRoLanguage.Greek,
        ["gre"] = SubsRoLanguage.Greek,
        ["pt"] = SubsRoLanguage.Portuguese,
        ["por"] = SubsRoLanguage.Portuguese,
        ["es"] = SubsRoLanguage.Spanish,
        ["spa"] = SubsRoLanguage.Spanish,
        ["alt"] = SubsRoLanguage.Other,
    };

    /// <summary>
    /// Gets the language's code in the Subs.ro API (<c>ro</c>, <c>ita</c>, <c>ung</c>...).
    /// </summary>
    /// <param name="language">The language.</param>
    /// <returns>The API code.</returns>
    public static string ToApiCode(this SubsRoLanguage language) => ApiCodes[language];

    /// <summary>
    /// Gets the language's three-letter code as Jellyfin reports it (<c>ron</c>, <c>ell</c>...).
    /// </summary>
    /// <param name="language">The language.</param>
    /// <returns>The three-letter code, <c>und</c> for other languages.</returns>
    public static string ToThreeLetterCode(this SubsRoLanguage language) =>
        language switch
        {
            SubsRoLanguage.Romanian => "ron",
            SubsRoLanguage.English => "eng",
            SubsRoLanguage.Italian => "ita",
            SubsRoLanguage.French => "fra",
            SubsRoLanguage.German => "deu",
            SubsRoLanguage.Hungarian => "hun",
            SubsRoLanguage.Greek => "ell",
            SubsRoLanguage.Portuguese => "por",
            SubsRoLanguage.Spanish => "spa",
            _ => "und",
        };

    /// <summary>
    /// Finds the language a code stands for. Accepts the API's codes and ISO 639-1 and 639-2
    /// codes, with or without a region (<c>pt-BR</c>).
    /// </summary>
    /// <param name="code">The code.</param>
    /// <returns>The language, or null if the code is empty or unknown.</returns>
    public static SubsRoLanguage? Parse(string? code)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return null;
        }

        var end = code.AsSpan().IndexOfAny('-', '_');
        var language = end < 0 ? code : code[..end];
        return Codes.TryGetValue(language.Trim(), out var result) ? result : null;
    }

    /// <summary>
    /// Works out the language of a search request. Jellyfin fills in the two-letter code from
    /// its own language list, so that is tried first.
    /// </summary>
    /// <param name="twoLetterCode">The request's two-letter language code.</param>
    /// <param name="language">The request's language, usually a three-letter code.</param>
    /// <returns>The language, <see cref="SubsRoLanguage.Other"/> if it is not one the API has, or
    /// null if the request names no language.</returns>
    public static SubsRoLanguage? Resolve(string? twoLetterCode, string? language)
    {
        if (string.IsNullOrWhiteSpace(twoLetterCode) && string.IsNullOrWhiteSpace(language))
        {
            return null;
        }

        return Parse(twoLetterCode) ?? Parse(language) ?? SubsRoLanguage.Other;
    }
}
