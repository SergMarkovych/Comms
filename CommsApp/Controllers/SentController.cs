using System.ComponentModel.DataAnnotations;
using Comms.App.Abstractions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Comms.App.Controllers
{
    [ApiController]
    [Route("api/comms/sent")]
    public class SentController(ISentMessageStore sent, IChannelAccessAuthorizer authorizer) : ControllerBase
    {
        [HttpGet]
        public async Task<IActionResult> List(
            [FromQuery] string channelId,
            [FromQuery][Range(1, int.MaxValue)] int? take,
            CancellationToken ct)
        {
            var scopedChannel = string.IsNullOrEmpty(channelId) ? null : channelId;

            if (!authorizer.IsAuthorized(User, scopedChannel))
            {
                return StatusCode(StatusCodes.Status403Forbidden);
            }

            var messages = await sent.ReadAsync(scopedChannel, ClampTake(take), ct).ConfigureAwait(false);
            return Ok(messages);
        }

        private static int ClampTake(int? take)
        {
            if (take == null)
            {
                return SentMessageReadDefaults.Limit;
            }

            if (take.Value < 1)
            {
                return 1;
            }

            return take.Value > SentMessageReadDefaults.MaxLimit
                ? SentMessageReadDefaults.MaxLimit
                : take.Value;
        }
    }
}
