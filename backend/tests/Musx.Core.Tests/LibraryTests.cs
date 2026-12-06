using Musx.Core.Entities;
using Musx.Core.Entities.M2M;
using NUnit.Framework;

namespace Musx.Core.Tests;

public class LibraryTests
{
    [Test]
    public void ListenersCanFavouriteAlbumsWithoutAddingThemToTheirOwnCollection()
    {
        var owner = new User();
        var listener = new User();
        var album = new Album { Owner = owner };
        owner.OwnedAlbums.Add(album);
        listener.FavouriteAlbums.Add(new FavouriteAlbum { User = listener, Album = album });

        Assert.That(listener.FavouriteAlbums.Single().Album, Is.SameAs(album));
        Assert.That(listener.OwnedAlbums, Is.Empty);
        Assert.That(owner.FavouriteAlbums, Is.Empty);
        Assert.That(owner.OwnedAlbums, Does.Contain(album));
    }
}
