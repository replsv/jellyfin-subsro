using Jellyfin.Plugin.SubsRo.Utilities;
using Xunit;

namespace Jellyfin.Plugin.SubsRo.Tests;

public class SubtitleMatchingHelperTests
{
    private const string Media = "Show.S02E05.1080p.BluRay.x264-GRP";

    [Theory]
    [InlineData("Show.S02.2018.WEB-DL.2160p/Its.Subtitle.S01E05.srt", 2)]
    [InlineData("WEB-DL/Show.S01.Complete.1080p/Show.S01E06.1080p.WEB-DL.srt", 1)]
    [InlineData("Show.S01-S06.WEB-DL/Show.S02E16.ro.srt", 2)]
    [InlineData("Sezoanele 1-3/Show.S03E01.srt", 3)]
    [InlineData("show.2013.s05e11.1080p.bluray.x264-rovers.srt", 5)]
    [InlineData("Show - 3x07 - Title.srt", 3)]
    [InlineData("Sezonul 4/Episodul 05.srt", 4)]
    [InlineData("Show.S03-2160p/Episodul 01.srt", 3)]
    [InlineData("Show - Sezonul 1-3/Show.S02E05.srt", 2)]
    [InlineData("Show.S02-10bit/Its.Subtitle.S01E05.srt", 2)]
    [InlineData("Show.S02\\Its.Subtitle.S01E05.srt", 2)]
    [InlineData("Show.5.1x264.1920x1080.srt", null)]
    [InlineData("Episodul 05.srt", null)]
    public void SeasonOf_ReadsFolderBeforeFileName(string entry, int? season) =>
        Assert.Equal(season, SubtitleMatchingHelper.SeasonOf(entry));

    [Fact]
    public void PackOfSeveralSeasons_PicksTheRequestedSeason() =>
        Assert.Equal(
            "BluRay/Show.S02E05.720p.WEB-DL.srt",
            SubtitleMatchingHelper.FindBestEpisodeMatch(
                [
                    "BluRay/Show.S01E05.1080p.BluRay.x264-GRP.srt",
                    "BluRay/Show.S02E05.720p.WEB-DL.srt",
                    "BluRay/Show.S03E05.1080p.BluRay.x264-GRP.srt",
                ],
                2,
                5,
                Media
            )
        );

    [Fact]
    public void PackOfOtherSeasons_HasNoMatch() =>
        Assert.Null(
            SubtitleMatchingHelper.FindBestEpisodeMatch(
                ["Show.S01E05.srt", "Show.S03E05.srt"],
                2,
                5,
                Media
            )
        );

    [Fact]
    public void FolderThatNamesAnEpisode_IsIgnoredForTheEpisode() =>
        Assert.Equal(
            "Show.S01E01-E08/Show.S01E01.srt",
            SubtitleMatchingHelper.FindBestEpisodeMatch(
                ["Show.S01E01-E08/Show.S01E05.srt", "Show.S01E01-E08/Show.S01E01.srt"],
                1,
                1
            )
        );

    [Fact]
    public void SeasonByEpisodeNames_MatchTheEpisode() =>
        Assert.Equal(
            "Show - 2x05 - The Longer Title.srt",
            SubtitleMatchingHelper.FindBestEpisodeMatch(
                ["Show - 2x04.srt", "Show - 2x05 - The Longer Title.srt", "Show - 2x06.srt"],
                2,
                5
            )
        );

    [Fact]
    public void PackThatNamesNoSeason_MatchesByEpisode() =>
        Assert.Equal(
            "Show.E05.srt",
            SubtitleMatchingHelper.FindBestEpisodeMatch(["Show.E04.srt", "Show.E05.srt"], 2, 5)
        );
}
