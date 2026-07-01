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
        public async Task<IActionResult> List([FromQuery] string channelId, CancellationToken ct)
        {
            var scopedChannel = string.IsNullOrEmpty(channelId) ? null : channelId;

            if (!authorizer.IsAuthorized(User, scopedChannel))
            {
                return StatusCode(StatusCodes.Status403Forbidden);
            }

            var messages = await sent.ReadAsync(scopedChannel, ct).ConfigureAwait(false);
            return Ok(messages);
        }
    }
}
