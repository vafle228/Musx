using Musx.Api.Models.Responses;

namespace Musx.Api.Models;

// У вручную выбранного примера нет ответа на карточку. Сохраняем место в исходном массиве.
internal sealed record TasteTransfer(Track Track, int Index, string? CardAnswer);
