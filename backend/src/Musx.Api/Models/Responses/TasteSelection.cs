namespace Musx.Api.Models.Responses;

public sealed record TasteSelection(
    string Step, TasteExample[] Examples, Track? Current, TasteAnswer[] Answers, int UndoCount = 0);
