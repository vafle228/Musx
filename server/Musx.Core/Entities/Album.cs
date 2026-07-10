using Musx.Core.Entities.M2M;

namespace Musx.Core.Entities;

public class Album
{
    public Guid Id { get; set; }
    public Uri Cover { get; set; }
    public string Name { get; set; }

    public User Owner { get; set; }
    public Guid OwnerId { get; set; }

    public List<Track> Tracks { get; set; }
    public List<FavouriteAlbum> FavouriteFor { get; set; }
}