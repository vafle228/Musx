namespace Musx.Api.Models.Responses;

public sealed record ImportCategoryResult(string Category, int Added, int Existing, int Unavailable, bool Failed);
