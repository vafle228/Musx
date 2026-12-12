using System.Net;
using System.Net.Http.Json;
using AwesomeAssertions;
using Musx.Api.IntegrationTests.Fixtures;
using Musx.Api.Models;
using Musx.Api.Models.Requests;
using Musx.Api.Models.Responses;
using NUnit.Framework;

namespace Musx.Api.IntegrationTests.Controllers;

[TestFixture]
public sealed class ProfileControllerTests : AccountFixture
{
    private const string Avatar = "data:image/jpeg;base64,/9j/4AAQSkZJRgABAQAAAQABAAD/2Q==";

    [Test]
    public async Task UpdateProfile_PreservesNameAndAvatar_WhenListenerLogsInAgain()
    {
        var session = await RegisterAsync();
        var change = new ProfileChange { Name = "  Полина  ", Avatar = Avatar };

        using var update = await Client.PatchAsJsonAsync("/me", change);

        update.StatusCode.Should().Be(HttpStatusCode.OK);
        var profile = await update.Content.ReadFromJsonAsync<Profile>();
        profile.Should().Be(session.Profile with { Name = "Полина", Avatar = new Uri(Avatar) });
        var credentials = new Credentials { Email = session.Profile.Email, Password = Password };
        using var login = await Client.PostAsJsonAsync("/session", credentials);
        (await login.Content.ReadFromJsonAsync<Session>())!.Profile.Should().Be(profile);
    }

    [Test]
    public async Task UpdateProfile_RemovesPhoto_WhenAvatarIsNull()
    {
        var session = await RegisterAsync();
        using var update = await Client.PatchAsJsonAsync("/me", new { avatar = Avatar });
        update.EnsureSuccessStatusCode();

        using var remove = await Client.PatchAsJsonAsync("/me", new { avatar = (string?)null });

        remove.StatusCode.Should().Be(HttpStatusCode.OK);
        (await Client.GetFromJsonAsync<Profile>("/me")).Should().Be(session.Profile);
    }

    [Test]
    public async Task UpdateProfile_PreservesBothChanges_WhenTwoDevicesEditDifferentFields()
    {
        var first = await RegisterAsync();
        var credentials = new Credentials { Email = first.Profile.Email, Password = Password };
        using var login = await Client.PostAsJsonAsync("/session", credentials);
        var second = (await login.Content.ReadFromJsonAsync<Session>())!;
        using var photo = await Client.PatchAsJsonAsync("/me", new { avatar = Avatar });
        photo.EnsureSuccessStatusCode();

        Authenticate(second.AccessToken);
        using var rename = await Client.PatchAsJsonAsync("/me", new { name = "  Полина  " });
        var updated = await rename.Content.ReadFromJsonAsync<Profile>();
        Authenticate(first.AccessToken);
        using var remove = await Client.PatchAsJsonAsync("/me", new { avatar = (string?)null });

        rename.StatusCode.Should().Be(HttpStatusCode.OK);
        updated.Should().Be(first.Profile with { Name = "Полина", Avatar = new Uri(Avatar) });
        remove.StatusCode.Should().Be(HttpStatusCode.OK);
        (await Client.GetFromJsonAsync<Profile>("/me")).Should().Be(first.Profile with { Name = "Полина" });
    }

    [Test]
    public async Task UpdateProfile_RejectsEmptyPatch_WhenNoFieldWasProvided()
    {
        await RegisterAsync();

        using var response = await Client.PatchAsJsonAsync("/me", new { });

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, "invalid");
    }

    [Test]
    public async Task UpdateProfile_RejectsNullName_EvenWhenPhotoIsValid()
    {
        var session = await RegisterAsync();

        using var response = await Client.PatchAsJsonAsync("/me", new { name = (string?)null, avatar = Avatar });

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, "invalid");
        (await Client.GetFromJsonAsync<Profile>("/me")).Should().Be(session.Profile);
    }

    [TestCase("    ", null)]
    [TestCase("А\nБ", null)]
    [TestCase("Анна", "https://example.com/remote.jpg")]
    [TestCase("Анна", "data:image/jpeg;base64,YWJj")]
    [TestCase("Анна", "data:image/jpeg;base64,not-base64")]
    public async Task UpdateProfile_KeepsData_WhenNameOrAvatarIsInvalid(string name, string? avatar)
    {
        var session = await RegisterAsync();

        using var response = await Client.PatchAsJsonAsync("/me", new ProfileChange { Name = name, Avatar = avatar });

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, "invalid");
        (await Client.GetFromJsonAsync<Profile>("/me")).Should().Be(session.Profile);
    }

    [Test]
    public async Task UpdateProfile_RejectsEmailChange_WhenRequestContainsEmail()
    {
        await RegisterAsync();

        using var response = await Client.PatchAsJsonAsync("/me", new { name = "Анна", email = "other@example.com", avatar = (string?)null });

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, "invalid");
    }

    [Test]
    public async Task UpdateAppearance_IsolatesStyles_WhenListenerSwitchesAccounts()
    {
        var first = await RegisterAsync();
        var appearance = new Appearance("dark", "solid", "peach");

        using var response = await Client.PutAsJsonAsync("/me/appearance", appearance);

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        var second = await RegisterAsync();
        second.Profile.Appearance.Should().Be(new Appearance("system", "auto", "wave"));
        Authenticate(first.AccessToken);
        (await Client.GetFromJsonAsync<Profile>("/me"))!.Appearance.Should().Be(appearance);
    }

    [TestCase("midnight", "glass", "mint")]
    [TestCase("light", "paper", "pink")]
    [TestCase("system", "auto", "green")]
    public async Task UpdateAppearance_RejectsUnknownOptions_WhenAValueIsOutsideTheDesignSystem(
        string theme, string material, string accent)
    {
        await RegisterAsync();

        using var response = await Client.PutAsJsonAsync("/me/appearance", new Appearance(theme, material, accent));

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, "invalid");
    }
}
