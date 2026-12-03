using Musx.Core.Entities.M2M;

namespace Musx.Core.Entities;

public class User
{
    public Guid Id { get; set; }
    public Uri Avatar { get; set; } = null!;
    public string Username { get; set; } = null!;

    public List<Album> OwnedAlbums { get; set; } = [];
    public List<FavouriteAlbum> FavouriteAlbums { get; set; } = [];
}
