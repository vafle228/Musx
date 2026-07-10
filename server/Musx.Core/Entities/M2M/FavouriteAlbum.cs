namespace Musx.Core.Entities.M2M;

public class FavouriteAlbum
{
    public User User { get; set; }
    public Guid UserId { get; set; }
    
    public Album Album { get; set; }
    public Guid AlbumId { get; set; }
};