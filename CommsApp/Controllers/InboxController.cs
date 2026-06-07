using Comms.App.Abstractions;
using Comms.Models;
using Microsoft.AspNetCore.Mvc;

namespace Comms.App.Controllers
{
    // The owner->AQueen inbound channel (ADR-0007, AB#363). AQueenApp long-polls GET for owner
    // messages; the Telegram receiver (AB#364) and tests POST messages in. Routed explicitly at
    // api/comms/inbox so it sits under the /api/comms API-key gate mounted in Startup.Configure
    // (the same gate that protects CommsController). ChatId-only authz on the inbound path is
    // AB#364's job, not this transport's.
    [ApiController]
    [Route("api/comms/inbox")]
    public class InboxController(IInboxStore inbox) : ControllerBase
    {
        private static readonly TimeSpan DefaultWait = TimeSpan.FromSeconds(30);
        private static readonly TimeSpan MaxWait = TimeSpan.FromSeconds(60);

        [HttpGet]
        public async Task<IActionResult> Poll(
            [FromQuery] string after,
            [FromQuery] int? wait,
            CancellationToken ct)
        {
            var result = await inbox.PollAsync(after, ClampWait(wait), ct).ConfigureAwait(false);

            // No new messages within the wait window => 204; the caller re-polls with the same cursor.
            return result.Messages.Count == 0 ? NoContent() : Ok(result);
        }

        [HttpPost]
        public async Task<IActionResult> Enqueue([FromBody] InboundMessage message, CancellationToken ct)
        {
            if (message == null
                || string.IsNullOrWhiteSpace(message.RunId)
                || string.IsNullOrWhiteSpace(message.Text))
            {
                return BadRequest();
            }

            // Mint the id server-side so callers can't collide / replay an id; default(Guid) bodies
            // (or any client-supplied id) get a fresh one.
            var stamped = message.Id == Guid.Empty ? message with { Id = Guid.NewGuid() } : message;

            await inbox.EnqueueAsync(stamped, ct).ConfigureAwait(false);

            return Accepted(new { id = stamped.Id });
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
