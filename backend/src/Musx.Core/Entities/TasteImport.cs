namespace Musx.Core.Entities;

public sealed class TasteImport
{
    public Guid UserId { get; init; }
    public required string Source { get; init; }
    public long Revision { get; set; }
    public string? Collection { get; set; }
    public string? History { get; set; }
}
