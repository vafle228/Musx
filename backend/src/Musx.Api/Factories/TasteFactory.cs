using System.Text.Json;
using Musx.Api.Models;
using Musx.Api.Models.Responses;
using Musx.Core.Entities;

namespace Musx.Api.Factories;

internal static class TasteFactory
{
    public static TasteSelection? Read(string? json) =>
        json is null ? null : JsonSerializer.Deserialize<TasteSelection>(json);

    public static TasteState Create(TastePreference row) =>
        new(row.Revision, row.Status, Read(row.Confirmed),
            row.Draft is null ? null : JsonSerializer.Deserialize<TasteDraft>(row.Draft));

    public static void Update(TastePreference row, TasteState state)
    {
        row.Revision = state.Revision;
        row.Status = state.Status;
        row.Confirmed = state.Confirmed is null ? null : JsonSerializer.Serialize(state.Confirmed);
        row.Draft = state.Draft is null ? null : JsonSerializer.Serialize(state.Draft, state.Draft.GetType());
    }
}
