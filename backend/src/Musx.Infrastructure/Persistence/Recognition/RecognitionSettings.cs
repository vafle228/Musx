namespace Musx.Infrastructure.Persistence.Recognition;

public sealed class RecognitionSettings
{
    public const string Section = "Recognition";
    public const string Algorithm = "stereo-1";
    public const int BufferBytes = 64 * 1024 * 1024;
    public const int RetryLimit = 5;
    public static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(60);

    public bool Youtube { get; init; }
    public bool Yandex { get; init; }
    public string Secret { get; init; } = "";
    public Uri? Endpoint { get; init; }
    public double LoadLimit { get; init; } = 0.85;

    public bool Valid() =>
        LoadLimit is > 0 and <= 1 && (!(Youtube || Yandex) ||
            Secret.Length >= 32 && Secret.All(c => c is >= '!' and <= '~'));

    public bool Allows(string id) =>
        id.StartsWith("ym:", StringComparison.Ordinal) ? Yandex : Youtube;
}
