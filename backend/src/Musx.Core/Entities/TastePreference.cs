namespace Musx.Core.Entities;

public sealed class TastePreference
{
    public Guid UserId { get; init; }
    public long Revision { get; set; }
    public string Status { get; set; } = "new";
    public string? Confirmed { get; set; }
    public string? Draft { get; set; }
}
