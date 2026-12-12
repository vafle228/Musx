namespace Musx.Infrastructure.Providers.Exceptions;

public sealed class MediaException : Exception
{
    internal MediaException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
