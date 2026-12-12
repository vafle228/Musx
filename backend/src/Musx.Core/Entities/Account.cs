namespace Musx.Core.Entities;

public sealed class Account
{
    public const string DefaultTheme = "system";
    public const string DefaultMaterial = "auto";
    public const string DefaultAccent = "wave";

    public Guid UserId { get; set; }
    public User User { get; set; } = null!;
    public string Email { get; set; } = null!;
    public string PasswordHash { get; set; } = null!;
    public string? ResetHash { get; set; }
    public DateTimeOffset? ResetExpiresAt { get; set; }
    public string Theme { get; set; } = DefaultTheme;
    public string Material { get; set; } = DefaultMaterial;
    public string Accent { get; set; } = DefaultAccent;
}
