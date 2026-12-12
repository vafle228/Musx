namespace Musx.Api.Models;

// Даже если гость передаст известный ему ID пользователя, их очереди останутся разными.
public readonly record struct PlaybackOwner(Guid Id, bool Guest = false);
