using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Web;

namespace Musx.Infrastructure.Providers.YouTube;

public sealed record YouTubeAudio(string Title, string Artist, TimeSpan Duration, Uri Url,
    long SizeBytes, string UserAgent, DateTimeOffset ExpiresAt);

public sealed class YouTubeException(string message) : Exception(message);

public interface IYouTubeResolver
{
    Task<YouTubeAudio> ResolveAsync(string videoId, CancellationToken cancellationToken);
}

public sealed class YouTubeResolver(string executable) : IYouTubeResolver
{
    public static bool IsValidId(string? videoId) =>
        videoId is { Length: 11 } && videoId.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    public async Task<YouTubeAudio> ResolveAsync(string videoId, CancellationToken cancellationToken)
    {
        if (!IsValidId(videoId)) throw new YouTubeException("Некорректный идентификатор видео YouTube.");
        cancellationToken.ThrowIfCancellationRequested();

        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            StandardOutputEncoding = Encoding.UTF8,
            RedirectStandardError = true,
            ArgumentList =
            {
                "--ignore-config", "--no-plugin-dirs", "--no-playlist", "--js-runtimes", "node",
                "--encoding", "utf-8", "--socket-timeout", "10", "--extractor-retries", "1",
                "--extractor-args", "youtube:skip=hls",
                "--format", "bestaudio[ext=m4a][protocol=https][filesize>0]",
                "--print", "%(.{id,title,artist,uploader,duration,filesize,url,http_headers})j",
                "--", $"https://www.youtube.com/watch?v={videoId}"
            }
        };

        using var process = new Process { StartInfo = start };
        try
        {
            process.Start();
        }
        catch (Win32Exception)
        {
            throw new YouTubeException("Не удалось запустить yt-dlp на сервере.");
        }

        // В stderr могут попасть подписанные URL. Читаем оба потока одновременно, без записи в журнал.
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.BaseStream.CopyToAsync(Stream.Null);
        try
        {
            await process.WaitForExitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            throw;
        }

        await Task.WhenAll(output, errors);
        if (process.ExitCode != 0) throw new YouTubeException("Не удалось получить звук с YouTube.");
        return ParseAudio(videoId, await output);
    }

    public static YouTubeAudio ParseAudio(string videoId, string json)
    {
        Metadata? data;
        try
        {
            data = JsonSerializer.Deserialize<Metadata>(json, JsonSerializerOptions.Web);
        }
        catch (JsonException)
        {
            throw new YouTubeException("Не удалось прочитать ответ yt-dlp.");
        }

        if (data is null || data.Id != videoId || string.IsNullOrWhiteSpace(data.Title)
            || !(data.Duration > 0 && data.Duration < TimeSpan.MaxValue.TotalSeconds) || data.Filesize <= 0
            || !Uri.TryCreate(data.Url, UriKind.Absolute, out var uri)
            || uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort || uri.UserInfo != ""
            || !uri.IdnHost.EndsWith(".googlevideo.com", StringComparison.OrdinalIgnoreCase))
        {
            throw new YouTubeException("YouTube не вернул подходящий аудиопоток.");
        }

        var expiry = HttpUtility.ParseQueryString(uri.Query)["expire"];
        if (!long.TryParse(expiry, out var seconds) || seconds <= DateTimeOffset.UtcNow.ToUnixTimeSeconds()
            || seconds > DateTimeOffset.MaxValue.ToUnixTimeSeconds())
        {
            throw new YouTubeException("Ссылка YouTube недействительна. Попробуйте ещё раз.");
        }

        return new YouTubeAudio(data.Title, data.Artist ?? data.Uploader ?? "YouTube",
            TimeSpan.FromSeconds(data.Duration), uri, data.Filesize,
            data.Headers?.GetValueOrDefault("User-Agent") ?? "Mozilla/5.0",
            DateTimeOffset.FromUnixTimeSeconds(seconds));
    }

    private sealed record Metadata(string? Id, string? Title, string? Artist, string? Uploader,
        double Duration, long Filesize, string? Url,
        [property: JsonPropertyName("http_headers")] Dictionary<string, string>? Headers);
}
