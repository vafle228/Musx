using System.Text.RegularExpressions;

namespace Musx.Infrastructure.Providers.YouTube;

internal static class YouTubeMusicFilter
{
    private static readonly TimeSpan LongRecording = TimeSpan.FromMinutes(15);
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking;

    private static readonly Regex Spoken = new(
        @"\b(интервью|подкаст\w*|реакци\w*|разбор\w*|обзор\w*|урок\w*|лекци\w*|новости|аудиокниг\w*|" +
        @"как (играть|научиться|учиться|сделать|приготовить)|рецепт\w*|сериал\w*|сери[яий]|фильм|документальный|трейлер|" +
        @"interviews?|podcasts?|reacts?|reacting|reactions?|reviews?|analysis|tutorials?|lessons?|first time hearing|" +
        @"how to (play|learn|make)|recipes?|audiobooks?|documentary|full movie|trailer|episode|ask me anything)\b", Options);

    private static readonly Regex Set = new(
        @"\b((dj|live|диджей)[ -]?(set|сет|mix)|music mix|микс|mixtape|мегамикс|boiler room|tracklist|треклист)\b", Options);

    private static readonly Regex Compilation = new(
        @"\b(set|сет|mix|gaming music|nonstop|lo-?fi|b2b|лучшие песни|сборник песен|сборник хитов)\b", Options);

    private static readonly Regex Discussion = new(
        @"\b(talks? about|talk show|ток-шоу|выпуск|сравнение|explained|comparison|awards|how does)\b", Options);

    private static readonly Regex EpisodeNumber = new(@"#\d{2,}\b", Options);

    private static readonly Regex Song = new(
        @"\b(official (music )?(video|audio)|audio|music video|lyrics?|mv|amv|fmv|acoustic|instrumental|feat|" +
        @"cover|remix|mashup|concert|karaoke|full album|soundtrack|piano version|клип|кавер|ремикс|м[эе]шап|концерт|караоке|саундтрек)\b", Options);

    public static string? Classify(string query, string title, string channel, string description, TimeSpan duration)
    {
        // Тема передачи бывает отдельной музыкальной записью.
        if (title.Contains("podcast theme", StringComparison.OrdinalIgnoreCase)
            || title.Contains("тема подкаста", StringComparison.OrdinalIgnoreCase))
            return "uncertain";

        if (Spoken.IsMatch(title) || Spoken.IsMatch(channel))
            return null;

        // «Mix» в описании может быть названием товара из рекламы. Ищем там только явные признаки сета.
        if (duration >= LongRecording && (Set.IsMatch(title) || Set.IsMatch(description) || Compilation.IsMatch(title)))
            return "mix";

        if (Song.IsMatch(title) || channel.EndsWith(" - Topic", StringComparison.OrdinalIgnoreCase)
            || description.StartsWith("Provided to YouTube by ", StringComparison.OrdinalIgnoreCase))
            return "music";

        // У интервью название часто состоит только из имени гостя.
        if (Spoken.IsMatch(query) || Spoken.IsMatch(description) || Discussion.IsMatch(title)
            || Discussion.IsMatch(query) || duration >= LongRecording && EpisodeNumber.IsMatch(title))
            return null;

        return "uncertain";
    }
}
