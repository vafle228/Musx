using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace Musx.Api.Models;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record Appearance(
    [Required, RegularExpression("^(system|light|dark)$")] string Theme,
    [Required, RegularExpression("^(auto|solid|glass)$")] string Material,
    [Required, RegularExpression("^(wave|peach|pink|mint|blue)$")] string Accent);
