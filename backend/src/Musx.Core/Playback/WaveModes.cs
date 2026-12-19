namespace Musx.Core.Playback;

public static class WaveModes
{
    public const string Familiar = "familiar";
    public const string Balanced = "balanced";
    public const string Discovery = "discovery";

    public static bool IsValid(string? mode) => mode is Familiar or Balanced or Discovery;
}
