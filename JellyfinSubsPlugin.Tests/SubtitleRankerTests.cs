using Jellyfin.Plugin.SubsRo.Models;
using Jellyfin.Plugin.SubsRo.Utilities;
using Xunit;

namespace Jellyfin.Plugin.SubsRo.Tests;

public class SubtitleRankerTests
{
    private const string File = "Movie.2024.1080p.WEB-DL.H264-FLUX";

    private static SubtitleItem Item(
        string? description = null,
        string? title = "Movie",
        int? year = null,
        SubtitleType type = SubtitleType.Movie
    ) =>
        new()
        {
            Title = title,
            Description = description,
            Year = year,
            Type = type,
        };

    private static int Movie(SubtitleItem item, string? file = File, int? year = null) =>
        SubtitleRanker.GetScore(item, file, year, null, null);

    private static int Episode(SubtitleItem item, int season, int episode, string? file = null) =>
        SubtitleRanker.GetScore(item, file, null, season, episode);

    [Fact]
    public void NothingToCompare_IsBaseScore()
    {
        Assert.Equal(SubtitleRanker.BaseScore, Movie(Item(), file: null));
    }

    [Fact]
    public void SameSource_AddsBonus()
    {
        Assert.Equal(20 + 35, Movie(Item("Traducere pentru WEB-DL")));
    }

    [Fact]
    public void SourceListedAmongOthers_AddsBonus()
    {
        Assert.Equal(20 + 35, Movie(Item("pentru BluRay & WEB-DL")));
    }

    [Fact]
    public void OtherSource_Penalizes()
    {
        Assert.Equal(20 - 10, Movie(Item("pentru BluRay")));
    }

    [Fact]
    public void NoSourceInDescription_IsNeutral()
    {
        Assert.Equal(20, Movie(Item("Traducere de calitate")));
    }

    [Fact]
    public void ReleaseGroupInDescription_AddsBonus()
    {
        Assert.Equal(20 + 20, Movie(Item("Sincronizat pentru FLUX")));
    }

    [Fact]
    public void ReleaseGroup_MatchesWholeWordsOnly()
    {
        Assert.Equal(20, Movie(Item("FLUXUS release")));
    }

    [Fact]
    public void HyphenatedTitle_IsNotTakenAsReleaseGroup()
    {
        Assert.Equal(20, Movie(Item("Subtitrare pentru Man"), file: "Ant-Man"));
    }

    [Fact]
    public void ResolutionInDescription_AddsBonus()
    {
        Assert.Equal(20 + 5, Movie(Item("Pentru 1080p")));
    }

    [Fact]
    public void CompleteSubtitle_AddsBonus()
    {
        Assert.Equal(20 + 5, Movie(Item("Traducere completa"), file: null));
    }

    [Fact]
    public void BestCase_IsNinetyFive()
    {
        var item = Item("Complet, WEB-DL FLUX 1080p", year: 2024);

        Assert.Equal(95, Movie(item, year: 2024));
    }

    [Theory]
    [InlineData(2024, 10)]
    [InlineData(2023, 0)]
    [InlineData(2025, 0)]
    [InlineData(2022, -15)]
    [InlineData(1999, -15)]
    public void Movie_YearDifference(int itemYear, int expectedChange)
    {
        var item = Item(year: itemYear);

        Assert.Equal(20 + expectedChange, Movie(item, file: null, year: 2024));
    }

    [Fact]
    public void WrongYear_LowersScoreButStaysListed()
    {
        Assert.True(Movie(Item(year: 1999), file: null, year: 2024) >= 0);
    }

    [Fact]
    public void NoRequestedYear_IgnoresItemYear()
    {
        Assert.Equal(20, Movie(Item(year: 1999), file: null, year: null));
    }

    [Fact]
    public void NoItemYear_IgnoresRequestedYear()
    {
        Assert.Equal(20, Movie(Item(year: null), file: null, year: 2024));
    }

    [Fact]
    public void SeriesArchive_IsNotComparedByYear()
    {
        var item = Item(year: 1999, type: SubtitleType.Series);

        Assert.Equal(20, Movie(item, file: null, year: 2024));
    }

    [Fact]
    public void Episode_OutsidePackRange_IsHidden()
    {
        Assert.True(Episode(Item("Sezonul 2, ep. 1-3", type: SubtitleType.Series), 2, 5) < 0);
    }

    [Fact]
    public void Episode_InsidePackRange_IsListed()
    {
        Assert.Equal(20, Episode(Item("Sezonul 2, ep. 1-3", type: SubtitleType.Series), 2, 3));
    }

    [Fact]
    public void Episode_ItemYearIsNeverUsed()
    {
        var item = Item("Sezonul 2", year: 1999, type: SubtitleType.Series);

        Assert.Equal(20, Episode(item, 2, 1));
    }

    [Theory]
    [InlineData("Sezonul 2, ep. 1-3", 2, 1, true)]
    [InlineData("Sezonul 2, ep. 1-3", 2, 3, true)]
    [InlineData("Sezonul 2, ep. 1-3", 2, 4, false)]
    [InlineData("Episoadele 4-6", 2, 5, true)]
    [InlineData("Episoadele 4-6", 2, 7, false)]
    [InlineData("Episodul 7", 2, 7, true)]
    [InlineData("Episodul 7", 2, 6, false)]
    [InlineData("Sezonul complet", 2, 6, true)]
    [InlineData("NOU! Episodul 3. Sezonul 2, ep. 1-3", 2, 1, true)]
    [InlineData("Lipseste S09E04", 9, 4, false)]
    [InlineData("Lipseste S09E04", 9, 5, true)]
    [InlineData("Lipseste S09E04", 8, 4, true)]
    public void CoversEpisode(string text, int season, int episode, bool expected)
    {
        Assert.Equal(expected, SubtitleRanker.CoversEpisode(text, season, episode));
    }

    [Theory]
    [InlineData("Movie.2024.1080p.WEB-DL.H264-FLUX", "FLUX")]
    [InlineData("Movie.2024.1080p.BluRay.x264-SPARKS", "SPARKS")]
    [InlineData("Show.S01E01.720p.HDTV.x264-LOL[rarbg]", "LOL")]
    [InlineData("Movie.2024.1080p.WEB-DL", null)]
    [InlineData("Movie (2024)", null)]
    [InlineData("Movie.2024.1080p.WEB-DL-X", null)]
    [InlineData("Ant-Man", null)]
    [InlineData("Spider-Man", null)]
    [InlineData("Ant-Man.2015.1080p.BluRay.x264-SPARKS", "SPARKS")]
    [InlineData("Spider-Man.2002.x265-GRP", "GRP")]
    public void ReleaseGroup(string fileName, string? expected)
    {
        Assert.Equal(expected, SubtitleRanker.ReleaseGroup(fileName));
    }

    [Theory]
    [InlineData("Movie.2024.1080p.BluRay.x264-GRP", ReleaseSource.BluRay)]
    [InlineData("Movie.2024.BDRip.x264-GRP", ReleaseSource.BluRay)]
    [InlineData("Movie.2024.1080p.WEBRip.x264-GRP", ReleaseSource.WebRip)]
    [InlineData("Movie.2024.1080p.WEB-DL.x264-GRP", ReleaseSource.WebDl)]
    [InlineData("Movie.2024.1080p.WEB.H264-GRP", ReleaseSource.WebDl)]
    [InlineData("Movie.2024.1080p.AMZN.x264-GRP", ReleaseSource.WebDl)]
    [InlineData("Show.S01E01.HDTV.x264-GRP", ReleaseSource.Hdtv)]
    [InlineData("Movie.2024.DVDRip.x264-GRP", ReleaseSource.Dvd)]
    [InlineData("Movie.2024.x264-GRP", null)]
    public void DetectSource(string text, ReleaseSource? expected)
    {
        Assert.Equal(expected, SubtitleRanker.DetectSource(text));
    }

    [Fact]
    public void DetectSources_ReturnsEveryMatch()
    {
        Assert.Equal(
            [ReleaseSource.BluRay, ReleaseSource.WebDl],
            SubtitleRanker.DetectSources("BluRay & WEB-DL")
        );
    }
}

public class SearchFieldTests
{
    [Theory]
    [InlineData(SearchField.ImdbId, "imdbid")]
    [InlineData(SearchField.TmdbId, "tmdbid")]
    [InlineData(SearchField.Title, "title")]
    [InlineData(SearchField.Release, "release")]
    public void ToApiValue_MatchesApiFieldName(SearchField field, string expected)
    {
        Assert.Equal(expected, field.ToApiValue());
    }

    [Theory]
    [InlineData(SearchField.ImdbId, true)]
    [InlineData(SearchField.TmdbId, true)]
    [InlineData(SearchField.Title, false)]
    [InlineData(SearchField.Release, false)]
    public void IsId_OnlyForIdLookups(SearchField field, bool expected)
    {
        Assert.Equal(expected, ((SearchField?)field).IsId());
    }

    [Fact]
    public void IsId_NothingFound_IsFalse()
    {
        Assert.False(((SearchField?)null).IsId());
    }
}
