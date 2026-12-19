using Microsoft.EntityFrameworkCore;
using Musx.Core.Entities;
using Musx.Core.Entities.M2M;
using Musx.Infrastructure.Persistence.Configurations;

namespace Musx.Infrastructure.Persistence;

public class AppDbContext : DbContext
{
    public AppDbContext(DbContextOptions<AppDbContext> options)
        : base(options)
    {
    }

    public DbSet<User> Users { get; set; }
    public DbSet<Account> Accounts { get; set; }
    public DbSet<DeviceSession> DeviceSessions { get; set; }
    public DbSet<Listening> Listenings { get; set; }
    public DbSet<DownloadMetadata> DownloadMetadata { get; set; }
    public DbSet<SavedPlayback> SavedPlaybacks { get; set; }
    public DbSet<WaveFeedback> WaveFeedback { get; set; }
    public DbSet<TastePreference> TastePreferences { get; set; }
    public DbSet<TasteImport> TasteImports { get; set; }
    public DbSet<Album> Albums { get; set; }
    public DbSet<Track> Tracks { get; set; }
    public DbSet<FavouriteAlbum> FavouriteAlbums { get; set; }
    public DbSet<Playlist> Playlists { get; set; }
    public DbSet<CollectionTrack> CollectionTracks { get; set; }
    public DbSet<SavedAlbum> SavedAlbums { get; set; }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfiguration(new UserConfiguration());
        modelBuilder.ApplyConfiguration(new AccountConfiguration());
        modelBuilder.ApplyConfiguration(new DeviceSessionConfiguration());
        modelBuilder.ApplyConfiguration(new ListeningConfiguration());
        modelBuilder.ApplyConfiguration(new DownloadMetadataConfiguration());
        modelBuilder.ApplyConfiguration(new SavedPlaybackConfiguration());
        modelBuilder.ApplyConfiguration(new WaveFeedbackConfiguration());
        modelBuilder.ApplyConfiguration(new TastePreferenceConfiguration());
        modelBuilder.ApplyConfiguration(new TasteImportConfiguration());
        modelBuilder.ApplyConfiguration(new TrackConfiguration());
        modelBuilder.ApplyConfiguration(new AlbumConfiguration());
        modelBuilder.ApplyConfiguration(new FavouriteAlbumConfiguration());
        modelBuilder.ApplyConfiguration(new PlaylistConfiguration());
        modelBuilder.ApplyConfiguration(new CollectionTrackConfiguration());
        modelBuilder.ApplyConfiguration(new SavedAlbumConfiguration());
    }
}
