using AwesomeAssertions;
using Musx.Core.Entities;
using Musx.Core.Entities.M2M;
using NUnit.Framework;

namespace Musx.Core.Tests;

public class LibraryTests
{
    [Test]
    public void AddFavouriteAlbum_PreservesOwnership_WhenListenerIsNotOwner()
    {
        // Arrange
        var owner = new User();
        var listener = new User();
        var album = new Album { Owner = owner };
        owner.OwnedAlbums.Add(album);

        // Act
        listener.FavouriteAlbums.Add(new FavouriteAlbum { User = listener, Album = album });

        // Assert
        listener.FavouriteAlbums.Should().ContainSingle().Which.Album.Should().BeSameAs(album);
        listener.OwnedAlbums.Should().BeEmpty();
        owner.FavouriteAlbums.Should().BeEmpty();
        owner.OwnedAlbums.Should().Contain(album);
    }
}
