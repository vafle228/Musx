using System.Net.Mime;
using Microsoft.AspNetCore.Mvc;
using Musx.Api.Exceptions;
using Musx.Api.Filters;
using Musx.Api.Models;
using Musx.Api.Models.Requests;
using Musx.Api.Models.Responses;
using Musx.Api.OpenApi;
using Musx.Api.Services;
using static Microsoft.AspNetCore.Http.StatusCodes;

namespace Musx.Api.Controllers;

[ApiController]
[Route("connections/yandex")]
[Tags("Account")]
[ServiceFilter<AccountSession>]
[ProducesProblem(Status401Unauthorized)]
public sealed class YandexConnectionController : ControllerBase
{
    private readonly AccountSession account;
    private readonly YandexConnections connections;
    private readonly PlaybackStore playback;

    public YandexConnectionController(AccountSession account, YandexConnections connections, PlaybackStore playback)
    {
        this.account = account;
        this.playback = playback;
        this.connections = connections;
    }

    [HttpGet(Name = "GetYandexConnection")]
    [EndpointSummary("Проверить подключение Яндекс Музыки")]
    [ProducesResponseType<YandexConnection>(Status200OK, MediaTypeNames.Application.Json)]
    public YandexConnection Get() => connections.Status(account.Id);

    [HttpPost(Name = "ConnectYandex")]
    [EndpointSummary("Получить код для входа на странице Яндекса")]
    [ProducesProblem(Status429TooManyRequests)]
    [ProducesProblem(Status503ServiceUnavailable)]
    [ProducesProblem(Status410Gone)]
    [ProducesResponseType<DeviceLogin>(Status200OK, MediaTypeNames.Application.Json)]
    public Task<DeviceLogin> StartAsync(CancellationToken cancellationToken) =>
        connections.StartAsync(account.Id, account.TokenHash, cancellationToken);

    [HttpPost("confirm", Name = "ConfirmYandex")]
    [EndpointSummary("Проверить подтверждение кода на исходном устройстве")]
    [ProducesProblem(Status410Gone)]
    [ProducesProblem(Status503ServiceUnavailable)]
    [ProducesProblem(Status400BadRequest)]
    [ProducesResponseType<YandexConnection>(Status200OK, MediaTypeNames.Application.Json)]
    public async Task<YandexConnection> ConfirmAsync([FromBody] ConfirmConnection request, CancellationToken cancellationToken)
    {
        var status = await connections.ConfirmAsync(account.Id, account.TokenHash, request.ConnectionId, cancellationToken);
        if (status.Connected)
            await playback.RefreshYandexAsync(new PlaybackOwner(account.Id), cancellationToken);

        return status;
    }

    [HttpDelete(Name = "DisconnectYandex")]
    [EndpointSummary("Отменить указанный вход или отключить Яндекс Музыку для аккаунта MusX")]
    [ProducesProblem(Status400BadRequest)]
    [ProducesResponseType(Status204NoContent)]
    public async Task<IActionResult> DisconnectAsync([FromQuery] Guid? connectionId, CancellationToken cancellationToken)
    {
        if (connectionId == Guid.Empty || connectionId is null && Request.Query.ContainsKey(nameof(connectionId)))
            throw new ApiException(ApiErrors.InvalidRequest);

        await playback.DisconnectYandexAsync(account.Id, connectionId, cancellationToken);

        return NoContent();
    }
}
