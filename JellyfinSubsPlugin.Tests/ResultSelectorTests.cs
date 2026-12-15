using Jellyfin.Plugin.SubsRo.Models;
using Jellyfin.Plugin.SubsRo.Utilities;
using MediaBrowser.Model.Providers;
using Xunit;

namespace Jellyfin.Plugin.SubsRo.Tests;

public class ResultSelectorTests
{
    private static List<RankedSubtitle> Ranked(params int[] scores) =>
        scores
            .Select(score => new RankedSubtitle(
                new RemoteSubtitleInfo { Id = $"s{score}" },
                new SubtitleItem(),
                score
            ))
            .ToList();

    [Fact]
    public void BestAboveThreshold_IsMarkedAndAllAreReturned()
    {
        var results = ResultSelector.Select(Ranked(60, 40, 20), 30, false);

        Assert.Equal(["s60", "s40", "s20"], results.Select(r => r.Id));
        Assert.True(results[0].IsHashMatch);
        Assert.NotEqual(true, results[1].IsHashMatch);
    }

    [Fact]
    public void BestBelowThreshold_IsNotMarked()
    {
        var results = ResultSelector.Select(Ranked(25, 20), 30, false);

        Assert.Equal(2, results.Count);
        Assert.All(results, r => Assert.NotEqual(true, r.IsHashMatch));
    }

    [Fact]
    public void ScoreEqualToThreshold_IsMarked()
    {
        var results = ResultSelector.Select(Ranked(30), 30, false);

        Assert.True(results[0].IsHashMatch);
    }

    [Fact]
    public void PerfectMatchRequired_ReturnsOnlyTheMarkedResult()
    {
        var results = ResultSelector.Select(Ranked(60, 40, 20), 30, true);

        Assert.Equal(["s60"], results.Select(r => r.Id));
    }

    [Fact]
    public void PerfectMatchRequired_BestBelowThreshold_ReturnsNothing()
    {
        Assert.Empty(ResultSelector.Select(Ranked(25, 20), 30, true));
    }

    [Fact]
    public void NoResults_ReturnsNothing()
    {
        Assert.Empty(ResultSelector.Select(Ranked(), 0, false));
        Assert.Empty(ResultSelector.Select(Ranked(), 0, true));
    }

    [Fact]
    public void ZeroThreshold_MarksTheBestResultAlways()
    {
        var results = ResultSelector.Select(Ranked(0), 0, true);

        Assert.Single(results);
    }
}
