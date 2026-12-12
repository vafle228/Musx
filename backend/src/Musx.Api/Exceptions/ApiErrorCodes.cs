namespace Musx.Api.Exceptions;

internal static class ApiErrorCodes
{
    public const string Unauthorized = "unauthorized";
    public const string Invalid = "invalid";
    public const string InvalidSource = "invalid_source";
    public const string InvalidTicket = "invalid_ticket";
    public const string InvalidRange = "invalid_range";
    public const string Busy = "busy";
    public const string Timeout = "timeout";
    public const string Internal = "internal_error";
    public const string Unavailable = "unavailable";
    public const string MediaUnavailable = "media_unavailable";
    public const string NotFound = "not_found";
    public const string AlreadyActive = "already_active";
    public const string Expired = "expired";
    public const string QueueChanged = "queue_changed";
}
