namespace Musx.Api.Models.Responses;

public sealed record TasteImportResult(bool HasData, ImportCategoryResult[] Results);
