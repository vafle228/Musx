namespace Musx.Api.Models;

internal sealed record ReviewTicket(MediaTicket Media, Guid GrantId, string SessionHash, string TrackId, Guid Revision);
