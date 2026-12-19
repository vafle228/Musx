using System.Text.Json.Serialization;
using Musx.Api.Models.Responses;

namespace Musx.Api.Models;

// Черновики прежних версий читаются без LastTransfer. Данные отмены остаются только в JSONB.
internal sealed record TasteDraft(
    string Step, TasteExample[] Examples, Track? Current, TasteAnswer[] Answers, int UndoCount = 0,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] TasteTransfer? LastTransfer = null)
    : TasteSelection(Step, Examples, Current, Answers, UndoCount);
