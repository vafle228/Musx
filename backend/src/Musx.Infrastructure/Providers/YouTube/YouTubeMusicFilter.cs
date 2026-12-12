using System.Text.RegularExpressions;
using Musx.Core.Playback;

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

    private static readonly Regex PodcastMusic = new(
        @"\b(podcast theme|тема подкаста|live on ([\w'-]+ )+podcast)\b", Options);

    private static readonly Regex FanVideo = new(@"\b(amv|fmv)\b", Options);
    private static readonly Regex SeriesEpisode = new(@"\b(episode|серия)\s+#?\d+\b", Options);

    private static readonly Regex Song = new(
        @"\b(official (music )?(video|audio)|audio|music video|lyrics?|mv|acoustic|instrumental|feat|" +
        @"cover|remix|mashup|concert|karaoke|full album|soundtrack|piano version|клип|кавер|ремикс|м[эе]шап|концерт|караоке|саундтрек)\b", Options);

    public static string? Classify(string query, string title, string channel, string description, TimeSpan duration)
    {
        if (Spoken.IsMatch(channel))
            return null;

        if (Spoken.IsMatch(title))
            return ClassifyAmbiguousTitle(title);

        // «Mix» в описании может быть названием товара из рекламы. Ищем там только явные признаки сета.
        if (duration >= LongRecording && (Set.IsMatch(title) || Set.IsMatch(description) || Compilation.IsMatch(title)))
            return TrackKinds.Mix;

        if (Song.IsMatch(title) || FanVideo.IsMatch(title) || channel.EndsWith(" - Topic", StringComparison.OrdinalIgnoreCase)
            || description.StartsWith("Provided to YouTube by ", StringComparison.OrdinalIgnoreCase))
            return TrackKinds.Music;

        // У интервью название часто состоит только из имени гостя.
        if (Spoken.IsMatch(query) || Spoken.IsMatch(description) || Discussion.IsMatch(title)
            || Discussion.IsMatch(query) || duration >= LongRecording && EpisodeNumber.IsMatch(title))
            return null;

        return TrackKinds.Uncertain;
    }

    private static string? ClassifyAmbiguousTitle(string title)
    {
        // У исполнения в подкасте и AMV может быть указана передача или серия.
        // Другие признаки разговора, например реакция на тот же клип, остаются в силе.
        var remaining = PodcastMusic.Replace(title, " ");
        if (FanVideo.IsMatch(title))
            remaining = SeriesEpisode.Replace(remaining, " ");

        return Spoken.IsMatch(remaining) ? null : TrackKinds.Uncertain;
    }
}
