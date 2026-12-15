using Jellyfin.Plugin.SubsRo.AutoDownload;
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
}
