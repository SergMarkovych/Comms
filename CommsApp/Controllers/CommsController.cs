using System.ComponentModel.DataAnnotations;
using Comms.App.Abstractions;
using Comms.App.Business.Comms;
using Comms.Dto;
using Comms.Models;
using Microsoft.AspNetCore.Mvc;

namespace Comms.App.Controllers
{
    // Closed-by-default via the authorization fallback policy (no [AllowAnonymous]). The active
    // scheme(s) are selected by Comms:Auth:Mode (ApiKey / Entra / Both); see ADR-0008.
    [ApiController]
    [Route("api/[controller]")]
    public class CommsController(ICommsFacade commsFacade, IForumTopicService forumTopics, IForumTopicFactory topicFactory) : ControllerBase
    {
        private static readonly TimeSpan DefaultWait = TimeSpan.FromSeconds(30);
        private static readonly TimeSpan MaxWait = TimeSpan.FromSeconds(60);

        [HttpPost("notify")]
        public async Task<IActionResult> Notify([FromBody] NotifyMessage message)
        {
            var result = await commsFacade.Notify(message).ConfigureAwait(false);
            return result.IsSuccess ? Accepted() : BadRequest(result.Error);
        }

        [HttpPost("requests")]
        public async Task<IActionResult> CreateRequest([FromBody] ApprovalRequest request)
        {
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
            var result = await commsFacade.AwaitAnswer(id, ClampWait(wait)).ConfigureAwait(false);

            // A success envelope with a null Value means "still pending after the wait" — re-poll.
            return result.Value == null ? NoContent() : Ok(result.Value);
        }

        [HttpPost("topics")]
        public async Task<IActionResult> CreateTopic([FromBody] CreateTopicRequest request)
        {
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
            var topics = string.IsNullOrEmpty(channelId) ? forumTopics : topicFactory.Get(channelId);
            var result = await topics.CloseAsync(messageThreadId, HttpContext.RequestAborted).ConfigureAwait(false);
            return result.IsSuccess ? Accepted() : BadRequest(result.Error);
        }

        [HttpGet("requests/{id}")]
        public async Task<IActionResult> GetStatus(Guid id)
        {
            var result = await commsFacade.GetStatus(id).ConfigureAwait(false);
            return result.IsSuccess ? Ok(result.Value) : NotFound(result.Error);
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
