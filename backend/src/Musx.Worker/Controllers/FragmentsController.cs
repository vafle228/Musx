using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Musx.Core.Recognition;
using Musx.Infrastructure.Persistence.Recognition;
using static Musx.Infrastructure.Recognition.AudioChunker;

namespace Musx.Worker.Controllers;

[ApiController]
public sealed class FragmentsController : ControllerBase
{
    private readonly RecognitionSettings settings;
    private readonly FragmentInbox inbox;
    private readonly AnalysisQueue queue;

    public FragmentsController(IOptions<RecognitionSettings> settings, FragmentInbox inbox, AnalysisQueue queue)
    {
        this.settings = settings.Value;
        this.inbox = inbox;
        this.queue = queue;
    }

    [HttpPost("fragments/{revision:guid}/{startMs:int}")]
    [RequestSizeLimit(MaxBufferedBytes)]
    public async Task<IActionResult> ReceiveAsync(Guid revision, int startMs, [FromQuery] string trackId,
        [FromHeader(Name = "Expires")] DateTimeOffset? expires, CancellationToken token)
    {
        if (!settings.Allows(trackId) || !CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(Request.Headers.Authorization.ToString()),
            Encoding.UTF8.GetBytes("Bearer " + settings.Secret)))
            return Unauthorized();

        if (Request.ContentLength is not (> 0 and <= MaxBufferedBytes) || expires == null ||
            startMs is < 0 or > int.MaxValue - AudioFingerprint.MaximumSeconds * 1000 ||
            Request.ContentType is not ("audio/mpeg" or "audio/mp4"))
            return BadRequest();

        if (await queue.RevisionAsync(trackId, DateTimeOffset.MaxValue, token) != revision)
            return Conflict();

        if (!await inbox.AcceptAsync(revision, Request.ContentType, startMs, (int)Request.ContentLength.Value,
                Request.Body, expires.Value, token))
            return StatusCode(StatusCodes.Status429TooManyRequests);

        if (await queue.ScheduleAsync(revision, trackId, token))
            return Accepted();

        inbox.Purge([revision]);
        return Conflict();
    }
}
