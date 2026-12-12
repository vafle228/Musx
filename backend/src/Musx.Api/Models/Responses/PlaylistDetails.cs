namespace Musx.Api.Models.Responses;

public sealed record PlaylistDetails(Guid Id, string Name, Track[] Tracks);
