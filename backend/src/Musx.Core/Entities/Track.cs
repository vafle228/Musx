using Musx.Core.Entities.Enums;

namespace Musx.Core.Entities;

public class Track
{
    public Guid Id { get; set; }

    public Album Album { get; set; } = null!;
    public Guid AlbumId { get; set; }

    public string Title { get; set; } = null!;
    public Platform Platform { get; set; }
    public string DownloadInfo { get; set; } = null!;
}
