using System.Text;

namespace Radar.Ingestion.Parsing;

/// <summary>What <see cref="TextCleaner"/> had to do to a value, beyond spacing.</summary>
[Flags]
public enum TextIssues
{
    None = 0,

    /// <summary>Broken encoding was repaired: UTF-8 read as Latin-1, or Windows-1252 punctuation read as Latin-1.</summary>
    Repaired = 1,

    /// <summary>The value has U+FFFD: the publisher had already lost a character, and it cannot be restored.</summary>
    Lost = 2,
}

/// <summary>
/// Cleans the free text of the Portal BASE files (object, description, party names). The raw JSON
/// stays as received in <c>contracts.raw</c>; only the parsed columns are cleaned.
/// <list type="number">
/// <item>Text written as UTF-8 and read as Latin-1 or Windows-1252 («GonÃ§alo») is decoded again, but
/// only where the bytes form valid UTF-8; text encoded twice («MourÃƒÂ£o») is decoded twice.</item>
/// <item>C1 control characters (U+0080–U+009F) are Windows-1252 punctuation read as Latin-1: U+0096 is
/// an en dash, U+0093/U+0094 are quotes. They become that punctuation; the five codes Windows-1252
/// leaves undefined are removed.</item>
/// <item>Other control characters become a space. In the files they mostly stand for a lost hyphen
/// («Bem␀Estar») and sometimes for a hyphenation break («inte␀grada»); the two cannot be told apart,
/// and a space keeps both words searchable.</item>
/// <item>Zero-width characters and soft hyphens are removed; no-break and other wide spaces become a
/// space; runs of spaces become one. A single-line value also loses its line breaks.</item>
/// </list>
/// </summary>
public static class TextCleaner
{
    /// <summary>Windows-1252 bytes 0x80–0x9F. '\0' marks the five codes it does not define.</summary>
    private const string Windows1252High =
        "€\0‚ƒ„…†‡ˆ‰Š‹Œ\0Ž\0\0‘’“”•–—˜™š›œ\0žŸ";

    private static readonly Dictionary<char, byte> Windows1252Bytes = BuildWindows1252Bytes();

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>Cleans a value shown on one line: titles and names.</summary>
    public static (string? Text, TextIssues Issues) Line(string? value) => Clean(value, multiline: false);

    /// <summary>Cleans a value that may have paragraphs: keeps single and double line breaks.</summary>
    public static (string? Text, TextIssues Issues) Block(string? value) => Clean(value, multiline: true);

    private static (string? Text, TextIssues Issues) Clean(string? value, bool multiline)
    {
        if (string.IsNullOrEmpty(value))
        {
            return (null, TextIssues.None);
        }

        var issues = TextIssues.None;
        // Some names were encoded twice («MourÃƒÂ£o»): each pass undoes one layer, so repeat until stable.
        var text = value;
        for (var pass = 0; pass < 3; pass++)
        {
            var repaired = RepairMojibake(text, ref issues);
            if (ReferenceEquals(repaired, text))
            {
                break;
            }

            text = repaired;
        }

        text = text.Replace("\r\n", "\n", StringComparison.Ordinal);
        var builder = new StringBuilder(text.Length);

        foreach (var ch in text)
        {
            switch (ch)
            {
                case '\uFFFD':
                    issues |= TextIssues.Lost;
                    builder.Append(ch);
                    break;
                case >= '\u0080' and <= '\u009F':
                    issues |= TextIssues.Repaired;
                    var mapped = Windows1252High[ch - 0x80];
                    if (mapped != '\0')
                    {
                        builder.Append(mapped);
                    }

                    break;
                case '\n' or '\r':
                    builder.Append(multiline ? '\n' : ' ');
                    break;
                case '\t':
                    builder.Append(' ');
                    break;
                case < ' ' or '\u007F':
                    builder.Append(' ');
                    break;
                case '\u200B' or '\u200C' or '\u200D' or '\u2060' or '\uFEFF' or '\u00AD':
                    break;
                case '\u00A0' or (>= '\u2000' and <= '\u200A') or '\u202F' or '\u205F' or '\u3000':
                    builder.Append(' ');
                    break;
                default:
                    builder.Append(ch);
                    break;
            }
        }

        var cleaned = multiline ? TidyLines(builder.ToString()) : CollapseSpaces(builder.ToString());
        return (cleaned.Length == 0 ? null : cleaned, issues);
    }

    /// <summary>
    /// Decodes runs that are UTF-8 bytes shown as Latin-1 or Windows-1252 characters: a lead
    /// character (U+00C2–U+00F4) followed by the right number of continuation characters.
    /// A run is replaced only if its bytes are valid UTF-8, so ordinary accented text is left alone.
    /// </summary>
    private static string RepairMojibake(string text, ref TextIssues issues)
    {
        StringBuilder? builder = null;
        var copied = 0;

        for (var i = 0; i < text.Length; i++)
        {
            var lead = text[i];
            var length = lead switch
            {
                >= '\u00C2' and <= '\u00DF' => 2,
                >= '\u00E0' and <= '\u00EF' => 3,
                >= '\u00F0' and <= '\u00F4' => 4,
                _ => 0,
            };
            if (length == 0 || i + length > text.Length)
            {
                continue;
            }

            var bytes = new byte[length];
            bytes[0] = (byte)lead;
            var ok = true;
            for (var k = 1; k < length && ok; k++)
            {
                ok = ByteOf(text[i + k]) is var b && b is >= 0x80 and <= 0xBF;
                bytes[k] = (byte)ByteOf(text[i + k]);
            }

            if (!ok)
            {
                continue;
            }

            string decoded;
            try
            {
                decoded = StrictUtf8.GetString(bytes);
            }
            catch (DecoderFallbackException)
            {
                continue;
            }

            builder ??= new StringBuilder(text.Length);
            builder.Append(text, copied, i - copied).Append(decoded);
            copied = i + length;
            i += length - 1;
            issues |= TextIssues.Repaired;
        }

        return builder is null ? text : builder.Append(text, copied, text.Length - copied).ToString();
    }

    /// <summary>The byte a character stands for when bytes were read as Latin-1 or Windows-1252; -1 if none.</summary>
    private static int ByteOf(char ch) =>
        ch <= '\u00FF' ? ch : Windows1252Bytes.TryGetValue(ch, out var b) ? b : -1;

    private static string CollapseSpaces(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (var ch in text)
        {
            if (ch == ' ' && (builder.Length == 0 || builder[^1] == ' '))
            {
                continue;
            }

            builder.Append(ch);
        }

        return builder.ToString().TrimEnd();
    }

    private static string TidyLines(string text)
    {
        var lines = text.Split('\n').Select(CollapseSpaces).ToList();
        var builder = new StringBuilder(text.Length);
        var blank = 0;
        foreach (var line in lines)
        {
            if (line.Length == 0)
            {
                blank++;
                continue;
            }

            if (builder.Length > 0)
            {
                builder.Append(blank > 0 ? "\n\n" : "\n");
            }

            builder.Append(line);
            blank = 0;
        }

        return builder.ToString();
    }

    private static Dictionary<char, byte> BuildWindows1252Bytes()
    {
        var map = new Dictionary<char, byte>();
        for (var i = 0; i < Windows1252High.Length; i++)
        {
            if (Windows1252High[i] != '\0')
            {
                map[Windows1252High[i]] = (byte)(0x80 + i);
            }
        }

        return map;
    }
}
