namespace Musx.Infrastructure.Providers.YouTube.Exceptions;

public sealed class MediaException : Exception
{
    internal MediaException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
