using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using Musx.Core.Entities;

namespace Musx.Api.Models.Requests;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record PlaylistName([Required, MaxLength(Playlist.NameLimit)] string Name);
