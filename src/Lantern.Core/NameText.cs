using System.Globalization;
using System.Text;

namespace Lantern.Core;

/// <summary>Turns names as people, files or text recognition write them into a comparable form.</summary>
public static class NameText
{
    /// <summary>Upper case letters and digits only; accents, punctuation and blanks are gone.</summary>
    public static string Key(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var c in Apart(text))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
            if (char.IsLetterOrDigit(c)) sb.Append(char.ToUpperInvariant(c));
        }
        return sb.ToString();
    }

    /// <summary>Letters and their accents as separate characters. Half an emoji (a text cut in the middle) is dropped: Normalize refuses it.</summary>
    private static string Apart(string text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            if (!char.IsSurrogate(text[i])) continue;
            if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1])) { i++; continue; }
            text = text.Remove(i--, 1);
        }
        return text.Normalize(NormalizationForm.FormD);
    }

    public static string Slug(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var c in Apart(text).ToLowerInvariant())
        {
            if (char.IsAsciiLetterOrDigit(c)) sb.Append(c);
            else if ((c is ' ' or '-' or '_' or '/') && sb.Length > 0 && sb[^1] != '-') sb.Append('-');
        }
        return sb.ToString().Trim('-');
    }

    /// <summary>
    /// Splits "COAL TOWER II" into its base key and layout number. Text recognition reads the thin capital I as
    /// l, 1 or |, so a last word made only of those counts as a numeral as well.
    /// </summary>
    public static (string Key, int Variant) Split(string text)
    {
        var words = text.Split([' ', '_', '-', '\t'], StringSplitOptions.RemoveEmptyEntries);
        if (words.Length > 1)
        {
            // "I I" read apart: join trailing strokes
            var end = words.Length;
            var tail = "";
            while (end > 1 && IsNumeral(words[end - 1])) tail = words[--end] + tail;
            if (tail.Length > 0 && Number(tail) is { } n) return (Key(string.Concat(words[..end])), n);
        }
        return (Key(text), 1);
    }

    private static bool IsNumeral(string w) =>
        w.Length <= 3 && (w.All(c => c is 'I' or 'l' or '|' or '1' or '!' or 'i' or 'V' or 'v')
                          || (w.Length == 1 && w[0] is >= '1' and <= '5'));

    private static int? Number(string w)
    {
        if (w.Length == 1 && w[0] is >= '1' and <= '5') return w[0] - '0';
        var s = new string(w.Select(c => c is 'V' or 'v' ? 'V' : 'I').ToArray());
        return s switch { "I" => 1, "II" => 2, "III" => 3, "IV" => 4, "V" => 5, _ => null };
    }

    /// <summary>1 = same, 0 = nothing in common (edit distance relative to the longer text).</summary>
    public static double Similarity(string a, string b)
    {
        var longest = Math.Max(a.Length, b.Length);
        return longest == 0 ? 0 : 1.0 - (double)Distance(a, b) / longest;
    }

    private static int Distance(string a, string b)
    {
        var prev = new int[b.Length + 1];
        var row = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++) prev[j] = j;
        for (var i = 1; i <= a.Length; i++)
        {
            row[0] = i;
            for (var j = 1; j <= b.Length; j++)
                row[j] = Math.Min(Math.Min(row[j - 1], prev[j]) + 1, prev[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
            (prev, row) = (row, prev);
        }
        return prev[b.Length];
    }
}
