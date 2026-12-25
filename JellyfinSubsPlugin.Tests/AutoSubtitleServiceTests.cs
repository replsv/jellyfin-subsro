using Jellyfin.Plugin.SubsRo.AutoDownload;
using MediaBrowser.Model.Entities;
using Xunit;

namespace Jellyfin.Plugin.SubsRo.Tests;

public class AutoSubtitleServiceTests
{
    [Theory]
    [InlineData("ro", true)]
    [InlineData("ron", true)]
    [InlineData("rum", true)]
    [InlineData("ro-RO", true)]
    [InlineData("RON", true)]
    [InlineData("rom", false)] // Romany
    [InlineData("eng", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsRomanianCode(string? code, bool expected) =>
        Assert.Equal(expected, AutoSubtitleService.IsRomanianCode(code));

    [Fact]
    public void HasMediaInfo_NoStreams_FileNotReadYet() =>
        Assert.False(AutoSubtitleService.HasMediaInfo([]));

    [Fact]
    public void HasMediaInfo_OnlyAnExternalSubtitle_FileNotReadYet() =>
        Assert.False(
            AutoSubtitleService.HasMediaInfo([
                new MediaStream
                {
                    Type = MediaStreamType.Subtitle,
                    Language = "ron",
                    IsExternal = true,
                },
            ])
        );

    [Theory]
    [InlineData(MediaStreamType.Video)]
    [InlineData(MediaStreamType.Audio)]
    public void HasMediaInfo_VideoOrAudioStream_FileRead(MediaStreamType type) =>
        Assert.True(AutoSubtitleService.HasMediaInfo([new MediaStream { Type = type }]));
}
