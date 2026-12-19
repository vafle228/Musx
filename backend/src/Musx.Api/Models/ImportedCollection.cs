namespace Musx.Api.Models;

// Запоминаем уже перенесённые ключи отдельно от текущего содержимого коллекции.
// Иначе следующий импорт восстановит удалённые вручную треки и плейлисты.
internal sealed class ImportedCollection
{
    public HashSet<string> Likes { get; init; } = [];
    public Dictionary<string, ImportedPlaylist> Playlists { get; init; } = [];
    public HashSet<string> Albums { get; init; } = [];
}
