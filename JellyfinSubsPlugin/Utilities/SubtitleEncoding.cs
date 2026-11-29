using System.Text;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.SubsRo.Utilities;

/// <summary>
/// Normalizes subtitle files to UTF-8. Many Romanian subtitles on subs.ro are saved as
/// windows-1250 / ISO-8859-2, which shows broken diacritics when read as UTF-8.
/// </summary>
internal static class SubtitleEncoding
{
    static SubtitleEncoding()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public static byte[] EnsureUtf8(string fileName, byte[] bytes, ILogger logger)
    {
        if (bytes.Length == 0)
        {
            return bytes;
        }

        if (IsUtf8Bom(bytes))
        {
            logger.LogDebug("Subs.ro: Stripped UTF-8 BOM from {File}", fileName);
            return bytes[3..];
        }

        if (IsValidUtf8(bytes))
        {
            return bytes;
        }

        // Most common encodings for Romanian subtitles first
        var candidates = new (string Name, Encoding Encoding)[]
        {
            ("windows-1250", Encoding.GetEncoding(1250)),
            ("iso-8859-2", Encoding.GetEncoding("iso-8859-2")),
            ("windows-1252", Encoding.GetEncoding(1252)),
        };

        foreach (var (name, encoding) in candidates)
        {
            var text = encoding.GetString(bytes);
            if (text.Contains('�', StringComparison.Ordinal))
            {
                continue;
            }

            logger.LogInformation(
                "Subs.ro: Converted subtitle {File} from {Encoding} to UTF-8",
                fileName,
                name
            );
            return Encoding.UTF8.GetBytes(text);
        }

        logger.LogWarning(
            "Subs.ro: Could not detect encoding for {File}; converted via Latin1 fallback",
            fileName
        );
        return Encoding.UTF8.GetBytes(Encoding.Latin1.GetString(bytes));
    }

    private static bool IsUtf8Bom(byte[] bytes) =>
        bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;

    private static bool IsValidUtf8(byte[] bytes)
    {
        try
        {
            _ = new UTF8Encoding(false, true).GetString(bytes);
            return true;
        }
        catch (DecoderFallbackException)
        {
            return false;
        }
    }
}
