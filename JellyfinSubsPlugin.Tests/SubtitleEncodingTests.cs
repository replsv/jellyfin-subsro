using System.Text;
using System.Text.Unicode;
using Jellyfin.Plugin.SubsRo.Utilities;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.SubsRo.Tests;

public class SubtitleEncodingTests
{
    // ş/ţ with cedilla exist in windows-1250; comma-below ș/ț do not.
    private const string Diacritics = "Ștefan și țara ăâî ĂÂÎ şţ ŞŢ";

    static SubtitleEncodingTests()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    private static byte[] Run(byte[] input) =>
        SubtitleEncoding.EnsureUtf8("test.srt", input, NullLogger.Instance);

    [Fact]
    public void Empty_ReturnsEmpty()
    {
        Assert.Empty(Run([]));
    }

    [Fact]
    public void ValidUtf8_IsReturnedUnchanged()
    {
        var input = Encoding.UTF8.GetBytes(Diacritics);

        Assert.Equal(input, Run(input));
    }

    [Fact]
    public void Utf8Bom_IsStripped()
    {
        var input = new byte[] { 0xEF, 0xBB, 0xBF }
            .Concat(Encoding.UTF8.GetBytes(Diacritics))
            .ToArray();

        Assert.Equal(Encoding.UTF8.GetBytes(Diacritics), Run(input));
    }

    [Fact]
    public void Windows1250_IsConvertedToUtf8()
    {
        const string text = "Şţefan şi ţara ăâî ĂÂÎ";
        var input = Encoding.GetEncoding(1250).GetBytes(text);

        Assert.Equal(Encoding.UTF8.GetBytes(text), Run(input));
    }

    [Fact]
    public void Utf16LittleEndianWithBom_IsConvertedToUtf8()
    {
        var input = Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes(Diacritics));

        Assert.Equal(Encoding.UTF8.GetBytes(Diacritics), Run(input.ToArray()));
    }

    [Fact]
    public void Utf16BigEndianWithBom_IsConvertedToUtf8()
    {
        var input = Encoding
            .BigEndianUnicode.GetPreamble()
            .Concat(Encoding.BigEndianUnicode.GetBytes(Diacritics));

        Assert.Equal(Encoding.UTF8.GetBytes(Diacritics), Run(input.ToArray()));
    }

    [Fact]
    public void AnyByteSequence_NeverThrowsAndYieldsValidUtf8()
    {
        var input = Enumerable.Range(0, 256).Select(b => (byte)b).ToArray();

        Assert.True(Utf8.IsValid(Run(input)));
    }
}
