using Musx.Core.Entities.M2M;

namespace Musx.Core.Entities;

public class Album
{
    public Guid Id { get; set; }
    public Uri Cover { get; set; } = null!;
    public string Name { get; set; } = null!;

    public User Owner { get; set; } = null!;
    public Guid OwnerId { get; set; }

    public List<Track> Tracks { get; set; } = [];
    public List<FavouriteAlbum> FavouriteFor { get; set; } = [];
}
