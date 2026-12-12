using Musx.Core.Entities;

namespace Musx.Api.Models.Responses;

public sealed record Profile(Guid UserId, string Name, string Email, Appearance Appearance, Uri? Avatar)
{
    public static Profile From(Account account) =>
        new(account.UserId, account.User.Username, account.Email,
            new Appearance(account.Theme, account.Material, account.Accent), account.User.Avatar);
}
