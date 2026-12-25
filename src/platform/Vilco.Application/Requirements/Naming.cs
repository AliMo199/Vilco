using System.Globalization;
using System.Text;

namespace Vilco.Application.Requirements;

/// <summary>Turns labels into identifiers. Labels without Latin letters fall back to a neutral name.</summary>
public static class Naming
{
    private const int MaxLength = 50;

    public static string Slug(string label, string fallback)
    {
        var slug = string.Join('-', Words(label)).ToLowerInvariant();
        return slug.Length == 0 ? fallback : Shorten(slug).Trim('-');
    }

    public static string Pascal(string label, string fallback)
    {
        var name = string.Concat(Words(label).Select(word => char.ToUpperInvariant(word[0]) + word[1..].ToLowerInvariant()));
        return name.Length == 0 || !char.IsAsciiLetter(name[0]) ? fallback : Shorten(name);
    }

    public static string Camel(string label, string fallback)
    {
        var name = Pascal(label, fallback);
        return char.ToLowerInvariant(name[0]) + name[1..];
    }

    public static string Plural(string slug)
    {
        if (slug.EndsWith('y') && slug.Length > 1 && !"aeiou".Contains(slug[^2]))
        {
            return slug[..^1] + "ies";
        }

        var needsEs = slug.EndsWith('s')
            || slug.EndsWith('x')
            || slug.EndsWith("ch", StringComparison.Ordinal)
            || slug.EndsWith("sh", StringComparison.Ordinal);
        return slug + (needsEs ? "es" : "s");
    }

    public static string Unique(string name, ISet<string> used, string separator = "")
    {
        var candidate = name;
        for (var number = 2; !used.Add(candidate); number++)
        {
            candidate = $"{name}{separator}{number}";
        }

        return candidate;
    }

    private static string Shorten(string value) => value.Length > MaxLength ? value[..MaxLength] : value;

    // Also splits camel case, so existing identifiers such as OrderLine survive.
    private static List<string> Words(string label)
    {
        var words = new List<string>();
        var current = new StringBuilder();
        var previous = ' ';
        foreach (var character in label.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(character) == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            var startsWord = char.IsAsciiLetterUpper(character) && char.IsAsciiLetterLower(previous);
            if ((startsWord || !char.IsAsciiLetterOrDigit(character)) && current.Length > 0)
            {
                words.Add(current.ToString());
                current.Clear();
            }

            if (char.IsAsciiLetterOrDigit(character))
            {
                current.Append(character);
            }

            previous = character;
        }

        if (current.Length > 0)
        {
            words.Add(current.ToString());
        }

        return words;
    }
}
