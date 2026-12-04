using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace gView.DataSources.Dxf;

/// <summary>A group of a DXF: its code and its value as text.</summary>
public readonly record struct DxfGroup(int Code, string Value)
{
    public double Number => double.TryParse(Value.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : 0;

    public int Integer => int.TryParse(Value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value
        : (int)Math.Round(Number);
}

/// <summary>
/// Reads the groups of an ASCII DXF. The encoding comes from the header: UTF-8 from R2007 (AC1021) on, before that
/// the code page of <c>$DWGCODEPAGE</c>. Binary DXF and DWG are refused.
/// </summary>
public static partial class DxfTokenizer
{
    private const string BinarySentinel = "AutoCAD Binary DXF";

    static DxfTokenizer()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    /// <summary>The groups of a file, in the encoding its header names.</summary>
    public static IEnumerable<DxfGroup> Read(string path)
    {
        var encoding = EncodingOf(path);
        using var reader = new StreamReader(path, encoding, detectEncodingFromByteOrderMarks: true);
        foreach (var group in Read(reader))
        {
            yield return group;
        }
    }

    public static IEnumerable<DxfGroup> Read(TextReader reader)
    {
        var line = 0;
        while (reader.ReadLine() is { } codeLine)
        {
            line++;
            if (codeLine.Trim().Length == 0 && reader.Peek() < 0)
            {
                yield break;
            }
            var value = reader.ReadLine() ?? throw new FormatException($"The DXF ends inside a group at line {line}");
            line++;
            if (!int.TryParse(codeLine.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var code))
            {
                throw new FormatException($"The DXF has no group code at line {line - 1}: {Shorten(codeLine)}");
            }
            yield return new DxfGroup(code, value);
            if (code == 0 && value.Trim() == "EOF")
            {
                yield break;
            }
        }
    }

    /// <summary>The encoding of a DXF from its header; refuses binary DXF and DWG.</summary>
    public static Encoding EncodingOf(string path)
    {
        var head = new byte[22];
        using (var stream = File.OpenRead(path))
        {
            var read = stream.Read(head, 0, head.Length);
            var text = Encoding.ASCII.GetString(head, 0, read);
            if (text.StartsWith(BinarySentinel, StringComparison.Ordinal))
            {
                throw new NotSupportedException($"{Path.GetFileName(path)} is a binary DXF: save it as ASCII DXF");
            }
            if (read >= 6 && text.StartsWith("AC10", StringComparison.Ordinal) && char.IsDigit(text[4]))
            {
                throw new NotSupportedException($"{Path.GetFileName(path)} is a DWG, not a DXF: save it as ASCII DXF");
            }
            if (read >= 3 && head[0] == 0xEF && head[1] == 0xBB && head[2] == 0xBF)
            {
                return new UTF8Encoding(false);
            }
        }

        string? version = null, codePage = null;
        using (var reader = new StreamReader(path, Encoding.Latin1))
        {
            string? variable = null;
            foreach (var group in Read(reader))
            {
                if (group.Code == 0 && group.Value.Trim() is "ENDSEC" or "EOF")
                {
                    break;
                }
                if (group.Code == 2 && group.Value.Trim() is "CLASSES" or "TABLES" or "BLOCKS" or "ENTITIES")
                {
                    break;
                }
                if (group.Code == 9)
                {
                    variable = group.Value.Trim();
                }
                else if (variable == "$ACADVER" && group.Code == 1)
                {
                    version = group.Value.Trim();
                }
                else if (variable == "$DWGCODEPAGE" && group.Code == 3)
                {
                    codePage = group.Value.Trim();
                }
            }
        }

        if (version is not null && string.CompareOrdinal(version, "AC1021") >= 0)
        {
            return new UTF8Encoding(false);
        }
        return CodePage(codePage);
    }

    /// <summary>The encoding of a <c>$DWGCODEPAGE</c>, e.g. <c>ANSI_1252</c>; Windows-1252 if unknown.</summary>
    public static Encoding CodePage(string? codePage)
    {
        var digits = codePage is null ? "" : new string(codePage.Where(char.IsDigit).ToArray());
        if (int.TryParse(digits, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number))
        {
            try
            {
                return Encoding.GetEncoding(number);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
            {
            }
        }
        return Encoding.GetEncoding(1252);
    }

    /// <summary>Text of a DXF with <c>\U+XXXX</c> as the character it stands for.</summary>
    public static string Unescape(string text)
        => text.Contains("\\U+", StringComparison.OrdinalIgnoreCase)
            ? UnicodeEscape().Replace(text, m => ((char)int.Parse(m.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture)).ToString())
            : text;

    /// <summary>The plain text of an MTEXT: paragraphs as line breaks, formatting codes removed.</summary>
    public static string PlainMText(string text)
    {
        var plain = Unescape(text);
        plain = plain.Replace("\\P", "\n", StringComparison.Ordinal).Replace("\\~", " ", StringComparison.Ordinal);
        plain = MTextCode().Replace(plain, "");
        plain = MTextStack().Replace(plain, m => $"{m.Groups[1].Value}/{m.Groups[2].Value}");
        plain = MTextBrace().Replace(plain, "");
        return plain.Replace("\\{", "{", StringComparison.Ordinal).Replace("\\}", "}", StringComparison.Ordinal).Replace("\\\\", "\\", StringComparison.Ordinal);
    }

    static private string Shorten(string text) => text.Length > 40 ? text[..40] + "…" : text;

    [GeneratedRegex(@"\\U\+([0-9A-Fa-f]{4})", RegexOptions.IgnoreCase)]
    private static partial Regex UnicodeEscape();

    // \f…; \F…; \H…; \W…; \Q…; \T…; \A…; \C…; \c…; \p…; and \L \l \O \o \K \k \N
    [GeneratedRegex(@"\\(?:[fFhHwWqQtTaAcCp][^;]*;|[LlOoKkN])")]
    private static partial Regex MTextCode();

    [GeneratedRegex(@"\\S([^\^#/;]*)[\^#/]([^;]*);")]
    private static partial Regex MTextStack();

    [GeneratedRegex(@"(?<!\\)[{}]")]
    private static partial Regex MTextBrace();
}
