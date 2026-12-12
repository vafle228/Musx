using Musx.Api.Models.Responses;

namespace Musx.Api.Exceptions;

internal sealed class ApiException : Exception
{
    public ApiError Error { get; }

    public ApiException(ApiError error, Exception? innerException = null)
        : base(error.Title, innerException)
    {
        Error = error;
    }
}
