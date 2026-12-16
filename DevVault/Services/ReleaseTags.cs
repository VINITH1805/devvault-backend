using System.Text.RegularExpressions;

namespace DevVault.Services;

internal static class ReleaseTags
{
    private static readonly (string Tag, string Pattern)[] Rules =
    [
        ("Security", @"\b(auth|authentication|authorization|oauth|jwt|security|passwords?|permissions?)\b"),
        ("Database", @"\b(database|postgresql|sql|migrations?|indexes|schema|queries)\b"),
        ("Performance", @"\b(performance|latency|caching|cache|optimized?|optimization)\b"),
        ("UI", @"\b(ui|css|angular|layout|responsive|dashboard|frontend)\b"),
        ("API", @"\b(api|endpoints?|rest|controllers?|routes?)\b"),
        ("Testing", @"\b(tests?|testing|xunit|integration tests?)\b")
    ];

    public static string[] Suggest(string? title, string? notes)
    {
        var text = $"{title}\n{notes}";
        return Rules.Where(rule => Regex.IsMatch(text, rule.Pattern,
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            .Select(rule => rule.Tag)
            .Take(3)
            .ToArray();
    }

    public static string Clean(string value) => value.Trim().TrimStart('#').Trim();

    public static bool TryNormalize(string[] input, out string[] tags)
    {
        tags = [];
        var unique = new List<string>();
        foreach (var item in input)
        {
            if (item is null) return false;
            var tag = Clean(item);
            if (tag.Length is 0 or > 32 || tag.Any(char.IsControl)) return false;
            if (!unique.Contains(tag, StringComparer.OrdinalIgnoreCase))
                unique.Add(tag);
            if (unique.Count > 10) return false;
        }
        tags = unique.ToArray();
        return true;
    }
}
