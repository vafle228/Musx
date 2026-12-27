using System.Text.RegularExpressions;

namespace Musx.Core.Catalog;

public static partial class RecordingVersion
{
    public static bool Changed(string previousTitle, string title, string? previousVersion, string? version)
    {
        if (!string.IsNullOrWhiteSpace(version) && Normalize(previousVersion ?? "") != Normalize(version))
            return true;
        if (previousTitle == title)
            return false;

        var before = Normalize(previousTitle);
        var after = Normalize(title);

        return before != after && (Treatment().IsMatch(before) || Treatment().IsMatch(after));
    }

    private static string Normalize(string value)
    {
        var words = Punctuation().Replace(value.ToLowerInvariant(), " ");

        return string.Join(' ', Presentation().Replace(words, "").Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    public static string[] Markers(string title) =>
        Treatment().Matches(Normalize(title)).Select(match => Kind(match.Value))
            .Distinct().Order(StringComparer.Ordinal).ToArray();

    // У YouTube год ремастера, место концерта или автор ремикса часто указаны только в названии.
    public static string Edition(string title, string? version)
    {
        var details = Brackets().Matches(title).Select(match => Normalize(match.Groups[1].Value))
            .Where(value => Treatment().IsMatch(value)).Append(Normalize(version ?? ""))
            .Select(value => Normalize(Treatment().Replace(value, " ")))
            .Where(value => value.Length > 0).Distinct().Order(StringComparer.Ordinal);
        var edition = string.Join(' ', details);

        return edition.Length == 0 && Treatment().IsMatch(Normalize(title)) ? Year().Match(title).Value : edition;
    }

    private static string Kind(string tag) => tag switch
    {
        "ремикс" => "remix",
        "remastered" or "ремастер" => "remaster",
        "концерт" => "live",
        "кавер" => "cover",
        "замедленная" => "slowed",
        "speed up" or "sped up" or "ускоренная" => "sped",
        "bass boosted" => "boosted",
        "8d" => "spatial",
        "mash up" or "мэшап" => "mashup",
        "radio edit" => "edit",
        _ => tag
    };

    [GeneratedRegex(@"[\[(]([^\[\]()]+)[\])]")]
    private static partial Regex Brackets();

    [GeneratedRegex(@"\b(?:19|20)\d{2}\b")]
    private static partial Regex Year();

    [GeneratedRegex(@"[^\p{L}\p{N}]+")]
    private static partial Regex Punctuation();

    [GeneratedRegex(@"\b(?:official )?(?:music )?(?:audio|video)\b|\bофициальный клип\b")]
    private static partial Regex Presentation();

    [GeneratedRegex(@"\b(?:remix|remaster(?:ed)?|live|slowed|speed up|sped up|nightcore|reverb|(?:bass )?boosted|8d|cover|mash ?up|(?:radio )?edit|clean|acoustic|ремикс|ремастер|концерт|кавер|замедленная|ускоренная|мэшап)\b")]
    private static partial Regex Treatment();
}
