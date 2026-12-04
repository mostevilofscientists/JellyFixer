using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace Jellyfin.Plugin.MetadataFixer;

/// <summary>Splitting multi-artist tags.</summary>
public static partial class Fixer
{
    /// <summary>Splits "A & B", "A, B", "A feat. B", "A // B"… into separate artists, as Jellyfin does for "A; B".</summary>
    internal static bool TrySplit(IReadOnlyList<string>? names, IEnumerable<string> separators, string[] exceptions, out string[] result)
    {
        result = Array.Empty<string>();
        // Longest first, so "//" wins over "/" and " feat. " over " feat ".
        var pattern = string.Join("|", separators.Where(s => !string.IsNullOrEmpty(s)).Distinct().OrderByDescending(s => s.Length).Select(Regex.Escape));
        if (names is null || pattern.Length == 0)
        {
            return false;
        }

        var split = names
            .SelectMany(n => SplitOne(n, pattern, exceptions))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (split.SequenceEqual(names))
        {
            return false;
        }

        result = split;
        return true;
    }

    private static IEnumerable<string> SplitOne(string name, string pattern, string[] exceptions)
    {
        // Shield real names like "Earth, Wind & Fire" so their own "," or "&" isn't treated as a separator.
        var shielded = new List<string>();
        foreach (var exception in exceptions.Where(e => !string.IsNullOrWhiteSpace(e)).OrderByDescending(e => e.Length))
        {
            int i, start = 0;
            while ((i = name.IndexOf(exception, start, StringComparison.OrdinalIgnoreCase)) >= 0)
            {
                shielded.Add(name.Substring(i, exception.Length));
                var placeholder = $"\u0001{shielded.Count - 1}\u0001";
                name = name.Remove(i, exception.Length).Insert(i, placeholder);
                start = i + placeholder.Length; // never rescan the placeholder itself
            }
        }

        return Regex.Split(name, pattern, RegexOptions.IgnoreCase)
            .Select(part => CleanPart(Regex.Replace(part, "\u0001(\\d+)\u0001", m => shielded[int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)])))
            .Where(part => part.Length > 0);
    }

    // "A (feat. B)" splits into "A (" and "B)": drop the brackets left dangling.
    private static string CleanPart(string part)
    {
        part = part.Trim().TrimEnd('(', '[').Trim();
        if ((part.EndsWith(')') && !part.Contains('(')) || (part.EndsWith(']') && !part.Contains('[')))
        {
            part = part[..^1].Trim();
        }

        return part;
    }
}
