using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using Musx.Core;
using Musx.Infrastructure.Providers.Yandex.Models;
using YandexMusic;
using YandexMusic.Models.Library;
using YandexMusic.Models.MusicHistory;
using YandexMusic.Models.Playlists;
using YandexMusic.Models.Tracks;
using YandexMusicException = Musx.Infrastructure.Providers.Yandex.Exceptions.YandexMusicException;

namespace Musx.Infrastructure.Providers.Yandex;

internal sealed class YandexImportReader
{
    private const int TrackBatchSize = 100;
    private static readonly string[] DateFormats = ["yyyy-MM-dd", "dd.MM.yyyy", "yyyyMMdd"];

    private readonly YandexMusicClient music;
    private readonly Dictionary<string, YandexTrack> tracks = [];
    private readonly List<YandexImportItem> items = [];
    private long unavailable;
    private YandexMusicApiException? rateLimit;

    public YandexImportReader(YandexMusicClient music)
    {
        this.music = music;
    }

    public async Task<YandexImportPage> ReadAsync(string category, CancellationToken cancellationToken)
    {
        switch (category)
        {
            case ImportCategory.Likes:
                await ReadLikesAsync(await UserIdAsync(cancellationToken), cancellationToken);
                break;
            case ImportCategory.Playlists:
                await ReadPlaylistsAsync(await UserIdAsync(cancellationToken), cancellationToken);
                break;
            case ImportCategory.Albums:
                await ReadAlbumsAsync(await UserIdAsync(cancellationToken), cancellationToken);
                break;
            case ImportCategory.History:
                await ReadHistoryAsync(cancellationToken);
                break;
            default:
                throw new YandexMusicException();
        }

        cancellationToken.ThrowIfCancellationRequested();
        return new YandexImportPage(items.ToArray(), (int)Math.Min(unavailable, int.MaxValue), rateLimit is not null);
    }

    private async Task<string> UserIdAsync(CancellationToken cancellationToken)
    {
        var status = await music.Account.GetStatusAsync(cancellationToken);
        if (status?.Account is not { Uid: > 0 } account)
            throw new YandexMusicException();

        return account.Uid.ToString(CultureInfo.InvariantCulture);
    }

    private async Task ReadLikesAsync(string userId, CancellationToken cancellationToken)
    {
        var library = await music.Library.GetLikedTracksAsync(userId, cancellationToken: cancellationToken);
        if (library is null || ProvidedList(library.Tracks) is not { } rows
            || library.Uid.ToString(CultureInfo.InvariantCulture) != userId)
            throw new YandexMusicException();

        var list = await ReadTracksAsync(rows, cancellationToken);
        items.AddRange(list.Select(track => new YandexImportItem(track.Id, track.Title, [track])));
    }

    private async Task ReadHistoryAsync(CancellationToken cancellationToken)
    {
        var history = await music.MusicHistory.GetAsync(cancellationToken: cancellationToken);
        if (history?.HistoryTabs is null)
            throw new YandexMusicException();

        var plays = new HashSet<(string Id, DateOnly? Day)>();
        var missing = new HashSet<string>();
        foreach (var tab in history.HistoryTabs)
        {
            if (tab?.Items is null)
            {
                unavailable++;
                continue;
            }

            var day = ParseDay(tab.Date);
            foreach (var group in tab.Items)
                CollectPlays(group, day, plays, missing);
        }

        await LoadMissingAsync(missing, cancellationToken);
        foreach (var (id, day) in plays)
        {
            if (!tracks.TryGetValue(id, out var track))
            {
                unavailable++;
                continue;
            }

            // Источник группирует включения по дням, без времени начала и длительности звучания.
            var key = day?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "undated";
            var date = day?.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
            items.Add(new YandexImportItem($"{key}:{id}", track.Title, [track], date));
        }
    }

    private void CollectPlays(MusicHistoryGroup? group, DateOnly? day,
        HashSet<(string Id, DateOnly? Day)> plays, HashSet<string> missing)
    {
        if (group?.Tracks is null)
        {
            unavailable++;
            return;
        }

        foreach (var entry in group.Tracks)
        {
            var data = entry?.Data;
            var full = data?.FullModel?.Track;
            var id = data?.ItemId?.TrackId ?? full?.Id;
            if (id is null && string.Equals(entry?.Type, "track", StringComparison.OrdinalIgnoreCase))
                id = data?.ItemId?.Id;

            if (CollectTrack(id, full, missing))
                plays.Add((id, day));
        }
    }

    private static DateOnly? ParseDay(string? value)
    {
        if (DateOnly.TryParseExact(value, DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
            return day;

        if (value is { Length: > 10 } && value[10] == 'T'
            && DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var timestamp))
            return DateOnly.FromDateTime(timestamp.Date);

        return null;
    }

    private async Task ReadAlbumsAsync(string userId, CancellationToken cancellationToken)
    {
        var response = await music.Library.GetLikedAlbumsAsync(userId, cancellationToken: cancellationToken);
        var albums = ProvidedList(response) ?? throw new YandexMusicException();
        var seen = new HashSet<string>();
        foreach (var saved in albums)
        {
            var id = saved is { Id: > 0 } ? saved.Id.ToString(CultureInfo.InvariantCulture) : saved?.Album?.Id;
            if (!YandexMusicProvider.IsValidId(id))
            {
                unavailable++;
                continue;
            }

            if (!seen.Add(id))
                continue;

            var album = await OptionalAsync(() => music.Albums.GetWithTracksAsync(id, cancellationToken), cancellationToken);
            var title = album?.Title?.Trim();
            if (album?.Volumes is null || album.Id != id || string.IsNullOrEmpty(title) || title.Contains('\0'))
            {
                unavailable++;
                continue;
            }

            var contents = album.Volumes.SelectMany(volume => volume ?? []).ToArray();
            var list = contents.Select(YandexTrackMapper.Map).OfType<YandexTrack>().ToArray();
            unavailable += contents.Length - list.Length;
            AddCollection(id, title, list.DistinctBy(track => track.Id).ToArray(), contents.Length,
                Math.Max(saved?.Album?.TrackCount ?? 0, Math.Max(album.TrackCount, album.Pager?.Total ?? 0)));
        }
    }

    private async Task ReadPlaylistsAsync(string userId, CancellationToken cancellationToken)
    {
        var owned = ProvidedList(await OptionalAsync(
            () => music.Playlists.GetByUserAsync(userId, cancellationToken), cancellationToken));
        var saved = ProvidedList(await OptionalAsync(
            () => music.Library.GetLikedPlaylistsAsync(userId, cancellationToken), cancellationToken));
        if (owned is null && saved is null)
            throw new YandexMusicException(innerException: rateLimit, rateLimited: rateLimit is not null);
        if (owned is null || saved is null)
            unavailable++;

        var keys = (owned ?? []).Select(list => (Key: PlaylistKey(list), Count: list?.TrackCount ?? 0))
            .Concat((saved ?? []).Select(like => (Key: SavedPlaylistKey(like), Count: like?.Playlist?.TrackCount ?? 0)));
        var seen = new HashSet<(long Owner, long Kind)>();
        foreach (var (key, expected) in keys)
        {
            if (key is not { Owner: > 0, Kind: > 0 })
            {
                unavailable++;
                continue;
            }

            if (!seen.Add(key))
                continue;

            var owner = key.Owner.ToString(CultureInfo.InvariantCulture);
            var kind = key.Kind.ToString(CultureInfo.InvariantCulture);
            var playlist = await OptionalAsync(
                () => music.Playlists.GetAsync(owner, kind, cancellationToken), cancellationToken);
            var title = playlist?.Title?.Trim();
            if (playlist is null || ProvidedList(playlist.Tracks) is not { } rows
                || PlaylistKey(playlist) != key || string.IsNullOrEmpty(title) || title.Any(char.IsControl))
            {
                unavailable++;
                continue;
            }

            var list = await ReadTracksAsync(rows, cancellationToken);
            AddCollection($"{owner}:{kind}", title, list, rows.Count,
                Math.Max(expected, Math.Max(playlist.TrackCount, playlist.Pager?.Total ?? 0)));
        }
    }

    // YandexMusic 0.7.0 подставляет Array.Empty<T>() при отсутствии result или tracks.
    // Настоящий JSON-массив, включая [], библиотека десериализует в List<T>.
    private static IReadOnlyList<T>? ProvidedList<T>(IReadOnlyList<T>? rows) =>
        ReferenceEquals(rows, Array.Empty<T>()) ? null : rows;

    private static (long Owner, long Kind) PlaylistKey(Playlist? playlist) =>
        (playlist is { Uid: > 0 } ? playlist.Uid : playlist?.Owner?.Uid ?? 0, playlist?.Kind ?? 0);

    private static (long Owner, long Kind) SavedPlaylistKey(Like? saved)
    {
        if (PlaylistKey(saved?.Playlist) is { Owner: > 0, Kind: > 0 } key)
            return key;

        if (saved?.Id?.Split(':') is [var owner, var kind]
            && long.TryParse(owner, NumberStyles.None, CultureInfo.InvariantCulture, out var uid)
            && long.TryParse(kind, NumberStyles.None, CultureInfo.InvariantCulture, out var number))
            return (uid, number);

        return default;
    }

    private void AddCollection(string id, string title, YandexTrack[] list, int received, int expected)
    {
        // SDK возвращает состав одним запросом и не даёт запросить следующую страницу.
        unavailable += Math.Max(0, expected - received);
        if (list.Length > 0 || received == 0 && expected == 0)
            items.Add(new YandexImportItem(id, title, list));
    }

    private async Task<YandexTrack[]> ReadTracksAsync(IReadOnlyList<TrackShort> rows, CancellationToken cancellationToken)
    {
        var ids = new List<string>();
        var missing = new HashSet<string>();
        foreach (var row in rows)
        {
            var id = string.IsNullOrEmpty(row?.Id) ? row?.Track?.Id : row.Id;
            if (CollectTrack(id, row?.Track, missing))
                ids.Add(id);
        }

        await LoadMissingAsync(missing, cancellationToken);
        var result = new List<YandexTrack>();
        foreach (var id in ids.Distinct())
        {
            if (tracks.TryGetValue(id, out var track))
                result.Add(track);
            else
                unavailable++;
        }

        return result.ToArray();
    }

    private bool CollectTrack([NotNullWhen(true)] string? id, Track? full, HashSet<string> missing)
    {
        if (!YandexMusicProvider.IsValidId(id) || full is not null && full.Id != id)
        {
            unavailable++;
            return false;
        }

        if (full is null)
            missing.Add(id);
        else if (YandexTrackMapper.Map(full) is { } track)
            tracks.TryAdd(track.Id, track);

        return true;
    }

    private async Task LoadMissingAsync(HashSet<string> missing, CancellationToken cancellationToken)
    {
        foreach (var ids in missing.Where(id => !tracks.ContainsKey(id)).Chunk(TrackBatchSize))
        {
            var batch = await OptionalAsync(() => music.Tracks.GetManyAsync(ids, cancellationToken), cancellationToken);
            foreach (var row in batch ?? [])
            {
                if (YandexTrackMapper.Map(row) is { } track && ids.Contains(track.Id))
                    tracks.TryAdd(track.Id, track);
            }
        }
    }

    private async Task<T?> OptionalAsync<T>(Func<Task<T>> request, CancellationToken cancellationToken) where T : class?
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (rateLimit is not null)
            return null;

        try
        {
            return await request();
        }
        catch (Exception exception) when (YandexMusicProvider.IsRequestFailure(exception, cancellationToken)
                                          && exception is not YandexMusicApiException { StatusCode: HttpStatusCode.Unauthorized })
        {
            if (exception is YandexMusicApiException { StatusCode: HttpStatusCode.TooManyRequests } limit)
                rateLimit = limit;
            return null;
        }
    }
}
