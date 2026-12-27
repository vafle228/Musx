namespace Musx.Api.Exceptions;

internal static class ApiErrorCodes
{
    public const string Unauthorized = "unauthorized";
    public const string AdministratorRequired = "administrator_required";
    public const string RecognitionConflict = "recognition_conflict";
    public const string InvalidCredentials = "invalid_credentials";
    public const string InvalidResetLink = "invalid_reset_link";
    public const string AccountExists = "account_exists";
    public const string Invalid = "invalid";
    public const string InvalidLink = "invalid_link";
    public const string TrackUnavailable = "track_unavailable";
    public const string AlbumTooLong = "album_too_long";
    public const string RateLimited = "rate_limited";
    public const string ProviderUnavailable = "provider_unavailable";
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
    public const string TasteChanged = "taste_changed";
    public const string SampleConflict = "sample_conflict";
}
