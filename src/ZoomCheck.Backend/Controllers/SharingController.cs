using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using ZoomCheck.Backend.Services;
using ZoomCheck.Core.Services;
using ZoomCheck.Infrastructure.Services;

namespace ZoomCheck.Backend.Controllers;

[ApiController, Route("api/sharing"), ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class SharingController(ZoomRelayService relay, AttendanceApplicationService attendance) : ControllerBase
{
    public sealed record Start(string? MeetingId, string? Group);

    private bool Local => Request.Host.Host == "localhost" ||
        (IPAddress.TryParse(Request.Host.Host, out var ip) && IPAddress.IsLoopback(ip));

    [HttpGet]
    public async Task<IActionResult> Status(CancellationToken ct)
        => Local ? Ok(await relay.GetSharingAsync(ct)) : NotFound();

    [HttpPost]
    public async Task<IActionResult> Create(Start request, CancellationToken ct)
    {
        if (!Local) return NotFound();
        if (!MeetingIdNormalizer.TryNormalize(request.MeetingId, out var id) || request.Group?.Length > 100)
            return BadRequest(new { reason = "meeting" });
        try
        {
            var state = await relay.StartSharingAsync(attendance, id, request.Group?.Trim() ?? "", ct);
            return state.Share is null ? Conflict(state) : Ok(state);
        }
        catch (ZoomRelayException ex) when (ex.SharingUnavailable)
        {
            return StatusCode(StatusCodes.Status501NotImplemented);
        }
        catch (Exception ex) when (ex is ZoomRelayException or HttpRequestException or OperationCanceledException or JsonException)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable);
        }
    }

    [HttpDelete]
    public async Task<IActionResult> Stop(CancellationToken ct)
        => Local ? Ok(new { confirmed = await relay.StopSharingAsync(ct) }) : NotFound();
}
