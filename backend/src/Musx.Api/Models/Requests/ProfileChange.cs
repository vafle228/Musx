using System.ComponentModel.DataAnnotations;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Serialization;

namespace Musx.Api.Models.Requests;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class ProfileChange
{
    [DisallowNull, MaxLength(100)]
    public string? Name
    {
        get;
        init
        {
            field = value;
            HasName = true;
        }
    }

    [MaxLength(64_000)]
    public string? Avatar
    {
        get;
        init
        {
            field = value;
            HasAvatar = true;
        }
    }

    internal bool HasName { get; private init; }
    internal bool HasAvatar { get; private init; }
}
