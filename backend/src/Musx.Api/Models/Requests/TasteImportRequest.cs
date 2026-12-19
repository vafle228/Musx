using System.Text.Json.Serialization;
using Musx.Core;

namespace Musx.Api.Models.Requests;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record TasteImportRequest(bool Likes, bool Playlists, bool Albums, bool History)
{
    internal IEnumerable<string> Selected()
    {
        if (Likes)
            yield return ImportCategory.Likes;
        if (Playlists)
            yield return ImportCategory.Playlists;
        if (Albums)
            yield return ImportCategory.Albums;
        if (History)
            yield return ImportCategory.History;
    }
}
