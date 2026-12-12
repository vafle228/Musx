namespace Musx.Core.Entities;

public sealed class DeviceSession
{
    public string TokenHash { get; set; } = null!;
    public Guid UserId { get; set; }
    public Account Account { get; set; } = null!;
    public DateTimeOffset ExpiresAt { get; set; }
}
