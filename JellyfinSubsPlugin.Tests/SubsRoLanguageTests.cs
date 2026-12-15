using Jellyfin.Plugin.SubsRo.Models;
using Xunit;

namespace Jellyfin.Plugin.SubsRo.Tests;

public class SubsRoLanguageTests
{
    [Theory]
    [InlineData("ro", SubsRoLanguage.Romanian)]
    [InlineData("ron", SubsRoLanguage.Romanian)]
    [InlineData("rum", SubsRoLanguage.Romanian)]
    [InlineData("RON", SubsRoLanguage.Romanian)]
    [InlineData("en", SubsRoLanguage.English)]
    [InlineData("eng", SubsRoLanguage.English)]
    [InlineData("it", SubsRoLanguage.Italian)]
    [InlineData("ita", SubsRoLanguage.Italian)]
    [InlineData("fr", SubsRoLanguage.French)]
    [InlineData("fra", SubsRoLanguage.French)]
    [InlineData("fre", SubsRoLanguage.French)]
    [InlineData("de", SubsRoLanguage.German)]
    [InlineData("deu", SubsRoLanguage.German)]
    [InlineData("ger", SubsRoLanguage.German)]
    [InlineData("hu", SubsRoLanguage.Hungarian)]
    [InlineData("hun", SubsRoLanguage.Hungarian)]
    [InlineData("ung", SubsRoLanguage.Hungarian)]
    [InlineData("el", SubsRoLanguage.Greek)]
    [InlineData("ell", SubsRoLanguage.Greek)]
    [InlineData("gre", SubsRoLanguage.Greek)]
    [InlineData("pt", SubsRoLanguage.Portuguese)]
    [InlineData("por", SubsRoLanguage.Portuguese)]
    [InlineData("pt-BR", SubsRoLanguage.Portuguese)]
    [InlineData("pt_pt", SubsRoLanguage.Portuguese)]
    [InlineData("es", SubsRoLanguage.Spanish)]
    [InlineData("spa", SubsRoLanguage.Spanish)]
    [InlineData("alt", SubsRoLanguage.Other)]
    public void Parse_KnownCodes(string code, SubsRoLanguage expected)
    {
        Assert.Equal(expected, SubsRoLanguageExtensions.Parse(code));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("jpn")]
    [InlineData("und")]
    public void Parse_EmptyOrUnknown_IsNull(string? code)
    {
        Assert.Null(SubsRoLanguageExtensions.Parse(code));
    }

    [Fact]
    public void Parse_Rom_IsRomanyNotRomanian()
    {
        Assert.Null(SubsRoLanguageExtensions.Parse("rom"));
    }

    [Theory]
    [InlineData(SubsRoLanguage.Romanian, "ro", "ron")]
    [InlineData(SubsRoLanguage.English, "en", "eng")]
    [InlineData(SubsRoLanguage.Italian, "ita", "ita")]
    [InlineData(SubsRoLanguage.French, "fra", "fra")]
    [InlineData(SubsRoLanguage.German, "ger", "deu")]
    [InlineData(SubsRoLanguage.Hungarian, "ung", "hun")]
    [InlineData(SubsRoLanguage.Greek, "gre", "ell")]
    [InlineData(SubsRoLanguage.Portuguese, "por", "por")]
    [InlineData(SubsRoLanguage.Spanish, "spa", "spa")]
    [InlineData(SubsRoLanguage.Other, "alt", "und")]
    public void Codes(SubsRoLanguage language, string apiCode, string threeLetterCode)
    {
        Assert.Equal(apiCode, language.ToApiCode());
        Assert.Equal(threeLetterCode, language.ToThreeLetterCode());
    }

    [Fact]
    public void EveryLanguage_HasCodes()
    {
        foreach (var language in Enum.GetValues<SubsRoLanguage>())
        {
            Assert.NotEmpty(language.ToApiCode());
            Assert.Equal(3, language.ToThreeLetterCode().Length);
        }
    }

    [Fact]
    public void EveryApiCode_ParsesBack()
    {
        foreach (var language in Enum.GetValues<SubsRoLanguage>())
        {
            Assert.Equal(language, SubsRoLanguageExtensions.Parse(language.ToApiCode()));
        }
    }

    [Fact]
    public void EveryThreeLetterCode_ParsesBack()
    {
        foreach (
            var language in Enum.GetValues<SubsRoLanguage>().Where(l => l != SubsRoLanguage.Other)
        )
        {
            Assert.Equal(language, SubsRoLanguageExtensions.Parse(language.ToThreeLetterCode()));
        }
    }

    [Fact]
    public void Resolve_PrefersTwoLetterCode()
    {
        Assert.Equal(SubsRoLanguage.Romanian, SubsRoLanguageExtensions.Resolve("ro", "eng"));
    }

    [Fact]
    public void Resolve_FallsBackToLanguage()
    {
        Assert.Equal(SubsRoLanguage.Romanian, SubsRoLanguageExtensions.Resolve(null, "ron"));
        Assert.Equal(SubsRoLanguage.German, SubsRoLanguageExtensions.Resolve("", "ger"));
    }

    [Fact]
    public void Resolve_UnknownLanguage_IsOther()
    {
        Assert.Equal(SubsRoLanguage.Other, SubsRoLanguageExtensions.Resolve("ja", "jpn"));
        Assert.Equal(SubsRoLanguage.Other, SubsRoLanguageExtensions.Resolve(null, "rom"));
    }

    [Fact]
    public void Resolve_NoLanguage_IsNull()
    {
        Assert.Null(SubsRoLanguageExtensions.Resolve(null, null));
        Assert.Null(SubsRoLanguageExtensions.Resolve("", " "));
    }
}
