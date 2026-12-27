using Musx.Api.Models.Responses;
using static Microsoft.AspNetCore.Http.StatusCodes;

namespace Musx.Api.Exceptions;

internal static class ApiErrors
{
    public static readonly ApiError Unauthorized =
        new(Status401Unauthorized, ApiErrorCodes.Unauthorized, "Сеанс недействителен. Войдите снова.");

    public static readonly ApiError AdministratorRequired =
        new(Status403Forbidden, ApiErrorCodes.AdministratorRequired, "Нужны права администратора MusX.");

    public static readonly ApiError RecognitionConflict =
        new(Status409Conflict, ApiErrorCodes.RecognitionConflict, "Проверьте допуск, текущую версию пары и ручные решения.");

    public static readonly ApiError InvalidCredentials =
        new(Status401Unauthorized, ApiErrorCodes.InvalidCredentials, "Неверная почта или пароль.");

    public static readonly ApiError InvalidResetLink =
        new(Status410Gone, ApiErrorCodes.InvalidResetLink, "Ссылка недействительна. Запросите новое письмо.");

    public static readonly ApiError ResetUnavailable =
        new(Status503ServiceUnavailable, ApiErrorCodes.Unavailable, "Сейчас не удаётся отправить письмо. Попробуйте позже.");

    public static readonly ApiError AccountExists =
        new(Status409Conflict, ApiErrorCodes.AccountExists, "Аккаунт с этой почтой уже есть.");

    public static readonly ApiError InvalidRequest =
        new(Status400BadRequest, ApiErrorCodes.Invalid, "Проверьте параметры запроса.");

    public static readonly ApiError InvalidLink =
        new(Status422UnprocessableEntity, ApiErrorCodes.InvalidLink, "Вставьте ссылку на запись YouTube или Яндекс Музыки.");

    public static readonly ApiError YandexNotConnected =
        new(Status422UnprocessableEntity, ApiErrorCodes.InvalidSource, "Подключите Яндекс Музыку в профиле.");

    public static readonly ApiError YandexUnavailable =
        new(Status503ServiceUnavailable, ApiErrorCodes.ProviderUnavailable, "Яндекс Музыка недоступна. Проверьте подключение в профиле.");

    public static readonly ApiError YandexTrackUnavailable =
        new(Status422UnprocessableEntity, ApiErrorCodes.TrackUnavailable, "Полная запись недоступна в Яндекс Музыке. Проверьте подписку.");

    public static readonly ApiError ConnectionExpired =
        new(Status410Gone, ApiErrorCodes.Expired, "Код больше не действует. Запросите новый код.");

    public static readonly ApiError TrackUnavailable =
        new(Status422UnprocessableEntity, ApiErrorCodes.TrackUnavailable, "Запись недоступна на YouTube.");

    public static readonly ApiError RateLimited =
        new(Status429TooManyRequests, ApiErrorCodes.RateLimited, "Слишком много запросов. Попробуйте чуть позже.");

    public static readonly ApiError ProviderUnavailable =
        new(Status503ServiceUnavailable, ApiErrorCodes.ProviderUnavailable, "Поиск на YouTube временно недоступен.");

    public static readonly ApiError InvalidTrack =
        new(Status400BadRequest, ApiErrorCodes.Invalid, "Нужен идентификатор записи.");

    public static readonly ApiError InvalidActivation =
        new(Status400BadRequest, ApiErrorCodes.Invalid, "Проверьте версию очереди и идентификатор подготовки.");

    public static readonly ApiError MissingEntry =
        new(Status404NotFound, ApiErrorCodes.NotFound, "Позиция или реакция не найдена.");

    public static readonly ApiError MissingPlaylist =
        new(Status404NotFound, ApiErrorCodes.NotFound, "Плейлист не найден.");

    public static readonly ApiError AlbumUnavailable =
        new(Status422UnprocessableEntity, ApiErrorCodes.TrackUnavailable, "В альбоме нет доступных записей YouTube.");

    public static readonly ApiError AlbumTooLong =
        new(Status422UnprocessableEntity, ApiErrorCodes.AlbumTooLong, "В альбоме больше 100 треков.");

    public static readonly ApiError EmptyWave =
        new(Status422UnprocessableEntity, ApiErrorCodes.TrackUnavailable, "Не удалось подобрать трек. Попробуйте начать с песни.");

    public static readonly ApiError InvalidSource =
        new(Status422UnprocessableEntity, ApiErrorCodes.InvalidSource, "Источник не соответствует записи.");

    public static readonly ApiError UnknownPlayback =
        new(Status404NotFound, ApiErrorCodes.NotFound, "У этого слушателя нет подтверждённого трека.");

    public static readonly ApiError SampleConflict =
        new(Status409Conflict, ApiErrorCodes.SampleConflict, "Данные противоречат сохранённому прослушиванию.");

    public static readonly ApiError TasteChanged =
        new(Status409Conflict, ApiErrorCodes.TasteChanged, "Музыкальный вкус изменён на другом устройстве.");

    public static readonly ApiError ExampleExpired =
        new(Status422UnprocessableEntity, ApiErrorCodes.Expired, "Обновите поиск и выберите пример ещё раз.");

    public static readonly ApiError InvalidTicket =
        new(Status401Unauthorized, ApiErrorCodes.InvalidTicket, "Ссылка недействительна или истекла.");

    public static readonly ApiError InvalidRange =
        new(Status416RangeNotSatisfiable, ApiErrorCodes.InvalidRange, "Запрошенный диапазон недоступен.");

    public static readonly ApiError Busy =
        new(Status503ServiceUnavailable, ApiErrorCodes.Busy, "Все обработчики заняты. Попробуйте чуть позже.");

    public static readonly ApiError Timeout =
        new(Status503ServiceUnavailable, ApiErrorCodes.Timeout, "Источник не ответил вовремя.");

    public static readonly ApiError Internal =
        new(Status500InternalServerError, ApiErrorCodes.Internal, "Не удалось обработать запрос.");
}
