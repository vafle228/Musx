using Musx.Api.Exceptions;
using Musx.Api.Models;

namespace Musx.Api.Extensions;

internal static class MediaResponseExtensions
{
    public static AudioRange SetMediaHeaders(this HttpResponse response, string? range, long size, string contentType)
    {
        response.Headers.AcceptRanges = "bytes";
        response.Headers.CacheControl = "private, no-store";

        if (AudioRange.Parse(range, size) is not { } bytes)
        {
            response.Headers.ContentRange = $"bytes */{size}";
            throw new ApiException(ApiErrors.InvalidRange);
        }

        response.ContentType = contentType;
        response.ContentLength = bytes.Length;

        if (range is not null)
        {
            response.StatusCode = StatusCodes.Status206PartialContent;
            response.Headers.ContentRange = $"bytes {bytes.Start}-{bytes.End}/{size}";
        }

        return bytes;
    }
}
