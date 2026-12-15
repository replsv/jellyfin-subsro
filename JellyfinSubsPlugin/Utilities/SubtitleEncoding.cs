using System.Text;
using System.Text.Unicode;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.SubsRo.Utilities;

/// <summary>
/// Normalizes subtitle files to UTF-8. Many Romanian subtitles on subs.ro are saved as
/// windows-1250, which shows broken diacritics when read as UTF-8.
/// </summary>
internal static class SubtitleEncoding
{
    private static readonly byte[] Utf8Bom = [0xEF, 0xBB, 0xBF];
    private static readonly byte[] Utf16LeBom = [0xFF, 0xFE];
    private static readonly byte[] Utf16BeBom = [0xFE, 0xFF];

    // Throws on undefined bytes instead of silently substituting them, so we can detect
    // content that is not windows-1250 and fall back to something else.
    private static readonly Encoding StrictWindows1250;

    static SubtitleEncoding()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        StrictWindows1250 = Encoding.GetEncoding(
            1250,
            EncoderFallback.ExceptionFallback,
            DecoderFallback.ExceptionFallback
        );
    }

    public static byte[] EnsureUtf8(string fileName, byte[] bytes, ILogger logger)
    {
        if (bytes.Length == 0)
        {
            return bytes;
        }

        var content = bytes.AsSpan();

        if (content.StartsWith(Utf16LeBom))
        {
            logger.LogInformation(
                "Subs.ro: Converted subtitle {File} from UTF-16LE to UTF-8",
                fileName
            );
            return Encoding.UTF8.GetBytes(Encoding.Unicode.GetString(content[2..]));
        }

        if (content.StartsWith(Utf16BeBom))
        {
            logger.LogInformation(
                "Subs.ro: Converted subtitle {File} from UTF-16BE to UTF-8",
                fileName
            );
            return Encoding.UTF8.GetBytes(Encoding.BigEndianUnicode.GetString(content[2..]));
        }

        var hasUtf8Bom = content.StartsWith(Utf8Bom);
        if (hasUtf8Bom)
        {
            logger.LogDebug("Subs.ro: Stripped UTF-8 BOM from {File}", fileName);
            content = content[Utf8Bom.Length..];
        }

        if (Utf8.IsValid(content))
        {
            return hasUtf8Bom ? content.ToArray() : bytes;
        }

        // Not UTF-8: assume windows-1250 (Central European, used by Romanian subtitles).
        try
        {
            var text = StrictWindows1250.GetString(content);
            logger.LogInformation(
                "Subs.ro: Converted subtitle {File} from windows-1250 to UTF-8",
                fileName
            );
            return Encoding.UTF8.GetBytes(text);
        }
        catch (DecoderFallbackException)
        {
            logger.LogWarning(
                "Subs.ro: Could not detect encoding for {File}; converted via Latin1 fallback",
                fileName
            );
            return Encoding.UTF8.GetBytes(Encoding.Latin1.GetString(content));
        }
    }
}
