namespace Musx.Core.Playback;

public static class WaveCategories
{
    public const string Favorite = "favorite";
    public const string Familiar = "familiar";
    public const string New = "new";

    public static bool IsValid(string? category) => category is Favorite or Familiar or New;
}
