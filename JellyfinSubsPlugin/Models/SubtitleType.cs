using System.Text.Json;
using System.Text.Json.Serialization;

namespace Jellyfin.Plugin.SubsRo.Models;

/// <summary>
/// What a Subs.ro subtitle is for.
/// </summary>
[JsonConverter(typeof(SubtitleTypeConverter))]
public enum SubtitleType
{
    /// <summary>A type this plugin doesn't know.</summary>
    Unknown,

    /// <summary>A movie.</summary>
    Movie,

    /// <summary>A series, or part of one.</summary>
    Series,
}

/// <summary>
/// Reads the API's <c>"movie"</c> and <c>"series"</c> values. Anything else becomes
/// <see cref="SubtitleType.Unknown"/> instead of failing the whole response.
/// </summary>
public class SubtitleTypeConverter : JsonConverter<SubtitleType>
{
    /// <inheritdoc />
    public override SubtitleType Read(
        ref Utf8JsonReader reader,
        Type typeToConvert,
        JsonSerializerOptions options
    )
    {
        if (reader.TokenType != JsonTokenType.String)
        {
            reader.Skip();
            return SubtitleType.Unknown;
        }

        return reader.GetString()?.ToLowerInvariant() switch
        {
            "movie" => SubtitleType.Movie,
            "series" => SubtitleType.Series,
            _ => SubtitleType.Unknown,
        };
    }

    /// <inheritdoc />
    public override void Write(
        Utf8JsonWriter writer,
        SubtitleType value,
        JsonSerializerOptions options
    ) =>
        writer.WriteStringValue(
            value switch
            {
                SubtitleType.Movie => "movie",
                SubtitleType.Series => "series",
                _ => null,
            }
        );
}
