using System.ComponentModel.DataAnnotations;
using Comms.App.Abstractions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Comms.App.Controllers
{
    // The owner->AQueen inbound channel (ADR-0007, AB#363). AQueenApp long-polls GET for owner
    // messages. Enqueue is in-process only: the Telegram receiver (AB#364) is the sole producer and
    // applies the owner-ChatId gate before calling IInboxStore.EnqueueAsync. There is intentionally
    // no HTTP enqueue action here — an unauthenticated POST would be a goal-injection bypass of that
    // ChatId gate (AB#452). The GET is closed-by-default via the authorization fallback policy
    // (ADR-0008), the same posture that protects CommsController.
    [ApiController]
    [Route("api/comms/inbox")]
    public class InboxController(IInboxStore inbox, IChannelAccessAuthorizer authorizer) : ControllerBase
    {
        private static readonly TimeSpan DefaultWait = TimeSpan.FromSeconds(30);
        private static readonly TimeSpan MaxWait = TimeSpan.FromSeconds(60);

        [HttpGet]
        public async Task<IActionResult> Poll(
            [FromQuery] string after,
            [FromQuery][Range(0, int.MaxValue)] int? wait,
            [FromQuery] string channelId,
            CancellationToken ct)
        {
            // channelId is optional: absent OR empty => null => poll all channels (the legacy consumer's
            // behavior). ASP.NET binds a present-but-empty ?channelId= to "", which would otherwise take
            // the filtered path and match zero rows (silent non-delivery + no eviction), so normalize "".
            var scopedChannel = string.IsNullOrEmpty(channelId) ? null : channelId;

            // Channel-scoped authorization (AB#718) governs the all-channels poll, subsuming the former
            // S1 channel-count guard: an all-channels poll (null) evicts acked rows across EVERY channel,
            // so only the admin key may run it. A per-channel key may poll ONLY its own channel; any other
            // target (a foreign channel, or all-channels) => 403. Back-compat: a single admin key issues
            // the "*" claim and reaches everything, so the legacy all-channels consumer is unaffected.
            if (!authorizer.IsAuthorized(User, scopedChannel))
            {
                return StatusCode(StatusCodes.Status403Forbidden);
            }

            var result = await inbox.PollAsync(after, scopedChannel, ClampWait(wait), ct).ConfigureAwait(false);

            // No new messages within the wait window => 204; the caller re-polls with the same cursor.
            return result.Messages.Count == 0 ? NoContent() : Ok(result);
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
