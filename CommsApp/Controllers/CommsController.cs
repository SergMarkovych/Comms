using System.ComponentModel.DataAnnotations;
using Comms.App.Abstractions;
using Comms.App.Business.Comms;
using Comms.Dto;
using Comms.Models;
using Comms.Types.Configurations;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace Comms.App.Controllers
{
    // Closed-by-default via the authorization fallback policy (no [AllowAnonymous]). The active
    // scheme(s) are selected by Comms:Auth:Mode (ApiKey / Entra / Both); see ADR-0008.
    [ApiController]
    [Route("api/[controller]")]
    public class CommsController(
        ICommsFacade commsFacade,
        IForumTopicService forumTopics,
        IForumTopicFactory topicFactory,
        IChannelAccessAuthorizer authorizer,
        IPendingRequestStore pendingRequests,
        IOptions<CommsSettings> settings) : ControllerBase
    {
        private static readonly TimeSpan DefaultWait = TimeSpan.FromSeconds(30);
        private static readonly TimeSpan MaxWait = TimeSpan.FromSeconds(60);

        private readonly string _defaultChannel = settings.Value.DefaultChannel;

        [HttpPost("notify")]
        public async Task<IActionResult> Notify([FromBody] NotifyMessage message)
        {
            if (!IsAuthorizedForChannel(message?.ChannelId))
            {
                return StatusCode(StatusCodes.Status403Forbidden);
            }

            var result = await commsFacade.Notify(message).ConfigureAwait(false);
            return result.IsSuccess ? Accepted() : BadRequest(result.Error);
        }

        [HttpPost("requests")]
        public async Task<IActionResult> CreateRequest([FromBody] ApprovalRequest request)
        {
            if (!IsAuthorizedForChannel(request?.ChannelId))
            {
                return StatusCode(StatusCodes.Status403Forbidden);
            }

            var result = await commsFacade.CreateRequest(request).ConfigureAwait(false);
            if (!result.IsSuccess)
            {
                return BadRequest(result.Error);
            }

            return AcceptedAtAction(nameof(GetStatus), new { id = result.Value.RequestId }, result.Value);
        }

        [HttpGet("requests/{id}/answer")]
        public async Task<IActionResult> GetAnswer(Guid id, [FromQuery][Range(0, int.MaxValue)] int? wait)
        {
            // Channel-scope the read BEFORE the long-poll await: load the row, authorize the caller against
            // its stored channel, and on miss return NotFound (not the long-poll) so a per-channel key can
            // neither read nor stall on another channel's request.
            if (!await IsAuthorizedForRequestAsync(id).ConfigureAwait(false))
            {
                return NotFound();
            }

            var result = await commsFacade.AwaitAnswer(id, ClampWait(wait)).ConfigureAwait(false);

            // A success envelope with a null Value means "still pending after the wait" — re-poll.
            return result.Value == null ? NoContent() : Ok(result.Value);
        }

        [HttpPost("topics")]
        public async Task<IActionResult> CreateTopic([FromBody] CreateTopicRequest request)
        {
            // Authorize before the validation backstop so an unauthorized caller cannot probe input rules.
            if (!IsAuthorizedForChannel(request?.ChannelId))
            {
                return StatusCode(StatusCodes.Status403Forbidden);
            }

            if (request == null || string.IsNullOrWhiteSpace(request.Name))
            {
                return BadRequest();
            }

            var topics = string.IsNullOrEmpty(request.ChannelId) ? forumTopics : topicFactory.Get(request.ChannelId);
            var result = await topics.CreateAsync(request.Name, HttpContext.RequestAborted).ConfigureAwait(false);
            return result.IsSuccess
                ? Ok(new CreateTopicResult { MessageThreadId = result.Value })
                : BadRequest(result.Error);
        }

        [HttpPost("topics/{messageThreadId:int}/close")]
        public async Task<IActionResult> CloseTopic(int messageThreadId, [FromQuery] string channelId)
        {
            if (!IsAuthorizedForChannel(channelId))
            {
                return StatusCode(StatusCodes.Status403Forbidden);
            }

            var topics = string.IsNullOrEmpty(channelId) ? forumTopics : topicFactory.Get(channelId);
            var result = await topics.CloseAsync(messageThreadId, HttpContext.RequestAborted).ConfigureAwait(false);
            return result.IsSuccess ? Accepted() : BadRequest(result.Error);
        }

        [HttpGet("requests/{id}")]
        public async Task<IActionResult> GetStatus(Guid id)
        {
            // A caller not authorized for the request's channel gets the SAME NotFound an unknown id
            // returns, so a cross-channel probe cannot tell "exists in another channel" from "unknown".
            if (!await IsAuthorizedForRequestAsync(id).ConfigureAwait(false))
            {
                return NotFound();
            }

            var result = await commsFacade.GetStatus(id).ConfigureAwait(false);
            return result.IsSuccess ? Ok(result.Value) : NotFound(result.Error);
        }

        // Resolve the effective target channel (null/empty => the default channel, matching
        // CommsFacade.ResolveChannelId's IsNullOrWhiteSpace) and authorize it against the caller's channel
        // claim. Runs in the CONTROLLER before any facade work so a per-channel key can never act on
        // another channel via the default-resolution path.
        private bool IsAuthorizedForChannel(string channelId)
        {
            var target = string.IsNullOrWhiteSpace(channelId) ? _defaultChannel : channelId;
            return authorizer.IsAuthorized(User, target);
        }

        // Channel-scope a request-id read: an unknown id and a request the caller cannot access both
        // resolve to "not authorized" so the endpoints return an indistinguishable NotFound.
        private async Task<bool> IsAuthorizedForRequestAsync(Guid requestId)
        {
            var row = await pendingRequests.GetRowAsync(requestId, HttpContext.RequestAborted).ConfigureAwait(false);
            return row != null && authorizer.IsAuthorized(User, row.ChannelId);
        }

        private static TimeSpan ClampWait(int? waitSeconds)
        {
            if (waitSeconds == null)
            {
                return DefaultWait;
            }

            if (waitSeconds.Value <= 0)
            {
                return TimeSpan.Zero;
            }

            var requested = TimeSpan.FromSeconds(waitSeconds.Value);
            return requested > MaxWait ? MaxWait : requested;
        }
    }
}
