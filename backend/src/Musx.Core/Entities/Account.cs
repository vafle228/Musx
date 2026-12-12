namespace Musx.Core.Entities;

public sealed class Account
{
    public Guid UserId { get; set; }
    public User User { get; set; } = null!;
    public string Email { get; set; } = null!;
    public string PasswordHash { get; set; } = null!;
}
