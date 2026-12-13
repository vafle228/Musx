namespace Musx.Api.Models.Responses;

public sealed record TasteState(long Revision, string Status, TasteSelection? Confirmed, TasteSelection? Draft);
