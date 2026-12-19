namespace Musx.Api.Models.Responses;

public record TasteSelection(
    string Step, TasteExample[] Examples, Track? Current, TasteAnswer[] Answers, int UndoCount = 0);
