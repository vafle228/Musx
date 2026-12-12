using Musx.Api.Exceptions;
using Musx.Api.Models.Responses;
using Musx.Core.Exceptions;
using Musx.Infrastructure.Providers.Exceptions;
using Musx.Infrastructure.Providers.Yandex.Exceptions;
using Musx.Infrastructure.Providers.YouTube.Exceptions;
using static Microsoft.AspNetCore.Http.StatusCodes;

namespace Musx.Api.Mappers;

internal sealed class ExceptionMapper
{
    private readonly Dictionary<Type, Func<Exception, ApiError>> mappings = [];

    public ExceptionMapper()
    {
        Register<ApiException>(exception => exception.Error);
        Register<PlaybackException>(MapPlayback);
        Register<BadHttpRequestException>(exception => ApiErrors.InvalidRequest with { Status = exception.StatusCode });
        Register<YandexMusicException>(exception => exception switch
        {
            { Unauthorized: true } => ApiErrors.YandexNotConnected,
            { Unavailable: true } => ApiErrors.YandexTrackUnavailable,
            _ => ApiErrors.YandexUnavailable
        });
        Register<YouTubeException>(exception =>
            new ApiError(Status503ServiceUnavailable, ApiErrorCodes.Unavailable, exception.Message));
        Register<MediaException>(exception =>
            new ApiError(Status503ServiceUnavailable, ApiErrorCodes.MediaUnavailable, exception.Message));
    }

    public ApiError Map(Exception exception)
    {
        for (var type = exception.GetType(); type is not null; type = type.BaseType)
        {
            if (mappings.TryGetValue(type, out var map))
                return map(exception);
        }

        return ApiErrors.Internal;
    }

    private void Register<TException>(Func<TException, ApiError> map) where TException : Exception =>
        mappings.Add(typeof(TException), exception => map((TException)exception));

    private static ApiError MapPlayback(PlaybackException exception) => exception.Code switch
    {
        PlaybackErrorCode.PreparationNotFound => new(Status404NotFound, ApiErrorCodes.NotFound, exception.Message),
        PlaybackErrorCode.AlreadyActive => new(Status409Conflict, ApiErrorCodes.AlreadyActive, exception.Message),
        PlaybackErrorCode.PreparationExpired => new(Status410Gone, ApiErrorCodes.Expired, exception.Message),
        PlaybackErrorCode.QueueChanged => new(Status409Conflict, ApiErrorCodes.QueueChanged, exception.Message),
        _ => ApiErrors.Internal
    };
}
