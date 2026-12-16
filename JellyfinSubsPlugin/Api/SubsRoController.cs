using System.ComponentModel.DataAnnotations;
using System.Net.Mime;
using Jellyfin.Plugin.SubsRo.AutoDownload;
using Jellyfin.Plugin.SubsRo.Exceptions;
using Jellyfin.Plugin.SubsRo.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.SubsRo.Api;

/// <summary>
/// Controller for Subs.ro API proxy endpoints.
/// </summary>
[ApiController]
[Route("Plugins/SubsRo")]
[Produces(MediaTypeNames.Application.Json)]
public class SubsRoController : ControllerBase
{
    private readonly ILogger<SubsRoController> _logger;
    private readonly SubsRoApiV1 _apiV1;
    private readonly AutoState _state;
    private readonly AutoSubtitleService _autoService;

    /// <summary>
    /// Initializes a new instance of the <see cref="SubsRoController"/> class.
    /// </summary>
    /// <param name="logger">The logger.</param>
    /// <param name="apiV1">The API client.</param>
    /// <param name="state">The auto download state.</param>
    /// <param name="autoService">The auto download service.</param>
    public SubsRoController(
        ILogger<SubsRoController> logger,
        SubsRoApiV1 apiV1,
        AutoState state,
        AutoSubtitleService autoService
    )
    {
        _logger = logger;
        _apiV1 = apiV1;
        _state = state;
        _autoService = autoService;
    }

    /// <summary>
    /// Gets the state of the automatic download.
    /// </summary>
    /// <returns>Queue size per reason, pause state and last feed check.</returns>
    [HttpGet("AutoStatus")]
    [Authorize(Policy = "RequiresElevation")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<object> GetAutoStatus()
    {
        return Ok(
            _state.Read(d => new
            {
                Queued = d.Queue.Count,
                Playback = d.Queue.Count(e => e.Reason == QueueReason.PlaybackStarted),
                NewUploads = d.Queue.Count(e => e.Reason == QueueReason.NewUpload),
                NewMedia = d.Queue.Count(e => e.Reason == QueueReason.NewMedia),
                LibraryScan = d.Queue.Count(e => e.Reason == QueueReason.LibraryScan),
                Added = d.Added.Count,
                NoMatch = d.NoMatch.Count,
                d.LastFeedCheck,
                PausedUntil = d.PausedUntil > DateTime.UtcNow ? d.PausedUntil : null,
                d.PauseReason,
            })
        );
    }

    /// <summary>
    /// Queues every item without a Romanian subtitle.
    /// </summary>
    /// <returns>How many items were queued.</returns>
    [HttpPost("ScanLibrary")]
    [Authorize(Policy = "RequiresElevation")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<object> ScanLibrary()
    {
        return Ok(new { Queued = _autoService.ScanLibrary() });
    }

    /// <summary>
    /// Reads the subs.ro feed of new uploads now.
    /// </summary>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>How many items were queued.</returns>
    [HttpPost("CheckNewUploads")]
    [Authorize(Policy = "RequiresElevation")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<ActionResult<object>> CheckNewUploads(CancellationToken cancellationToken)
    {
        var queued = await _autoService.CheckFeedAsync(cancellationToken).ConfigureAwait(false);
        return Ok(new { Queued = queued });
    }

    /// <summary>
    /// Resumes a queue paused because of the API quota; the worker tries again within a minute.
    /// </summary>
    /// <returns>No content.</returns>
    [HttpPost("Resume")]
    [Authorize(Policy = "RequiresElevation")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public ActionResult Resume()
    {
        _state.Update(d => d.PausedUntil = null);
        return NoContent();
    }

    /// <summary>
    /// Validates an API key by checking quota.
    /// </summary>
    /// <param name="apiKey">The API key to validate.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The quota information if valid.</returns>
    [HttpGet("ValidateApiKey")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status500InternalServerError)]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable)]
    public async Task<ActionResult<QuotaResponse>> ValidateApiKey(
        [FromQuery, Required] string apiKey,
        CancellationToken cancellationToken
    )
    {
        _logger.LogInformation("Validating API key");

        if (string.IsNullOrWhiteSpace(apiKey))
        {
            _logger.LogWarning("API key is empty");
            return BadRequest(new { error = "API key is required" });
        }

        try
        {
            var quotaResponse = await _apiV1
                .GetQuotaAsync(apiKey, cancellationToken)
                .ConfigureAwait(false);

            if (quotaResponse == null)
            {
                _logger.LogWarning("API key validation failed - unexpected response");
                return StatusCode(
                    StatusCodes.Status502BadGateway,
                    new { error = "Unexpected response from Subs.ro" }
                );
            }

            _logger.LogInformation("API key validated successfully");
            return Ok(quotaResponse);
        }
        catch (InvalidApiKeyException)
        {
            _logger.LogWarning("API key validation failed - invalid API key");
            return Unauthorized(new { error = "Invalid API key" });
        }
        catch (ServiceUnavailableException ex)
        {
            _logger.LogWarning("API key validation failed - {Message}", ex.Message);
            return StatusCode(
                StatusCodes.Status503ServiceUnavailable,
                new { error = "Subs.ro is unavailable right now. Try again later." }
            );
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error validating API key");
            return StatusCode(
                StatusCodes.Status500InternalServerError,
                new { error = "Failed to validate API key" }
            );
        }
    }
}
