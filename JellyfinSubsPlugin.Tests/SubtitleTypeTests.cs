using System.Text.Json;
using Jellyfin.Plugin.SubsRo.Models;
using Xunit;

namespace Jellyfin.Plugin.SubsRo.Tests;

public class SubtitleTypeTests
{
    private static SubtitleType Read(string json) =>
        JsonSerializer.Deserialize<SubtitleItem>(json)!.Type;

    [Theory]
    [InlineData("""{"type":"movie"}""", SubtitleType.Movie)]
    [InlineData("""{"type":"series"}""", SubtitleType.Series)]
    [InlineData("""{"type":"Series"}""", SubtitleType.Series)]
    public void KnownTypes(string json, SubtitleType expected)
    {
        Assert.Equal(expected, Read(json));
    }

    [Theory]
    [InlineData("""{"type":"documentary"}""")]
    [InlineData("""{"type":""}""")]
    [InlineData("""{"type":null}""")]
    [InlineData("""{"type":3}""")]
    [InlineData("""{"type":{"a":1}}""")]
    [InlineData("""{}""")]
    public void UnknownOrMissing_IsUnknownAndDoesNotFail(string json)
    {
        Assert.Equal(SubtitleType.Unknown, Read(json));
    }

    [Fact]
    public void UnknownType_KeepsTheRestOfTheItem()
    {
        var item = JsonSerializer.Deserialize<SubtitleItem>(
            """{"type":{"a":1},"title":"Movie","year":2024}"""
        )!;

        Assert.Equal("Movie", item.Title);
        Assert.Equal(2024, item.Year);
    }

    [Theory]
    [InlineData(SubtitleType.Movie, "movie")]
    [InlineData(SubtitleType.Series, "series")]
    public void WritesTheApiValue(SubtitleType type, string expected)
    {
        var json = JsonSerializer.Serialize(new SubtitleItem { Type = type });

        Assert.Contains($"\"type\":\"{expected}\"", json);
    }
}
