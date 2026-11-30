#nullable enable

using System;
using System.Linq;

namespace gView.Interoperability.OGC.Extensions;

internal static class StringExtensions
{
    /// <summary>A KVP value: + is a blank, %xx escapes; a malformed escape leaves the value as it is</summary>
    public static string UrlDecode(this string value)
    {
        try
        {
            return Uri.UnescapeDataString(value.Replace('+', ' '));
        }
        catch (UriFormatException)
        {
            return value;
        }
    }

    public static string? NullIfEmpty(this string? value) => String.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// <summary>"a, b,,c" → [a, b, c]</summary>
    public static string[] SplitList(this string? value)
        => String.IsNullOrWhiteSpace(value)
            ? []
            : value.Split(',').Select(v => v.Trim()).Where(v => v.Length > 0).ToArray();
}
