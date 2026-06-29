using System.ComponentModel.DataAnnotations;
using Comms.App.Abstractions;
using Comms.Types.Configurations;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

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
    public class InboxController(IInboxStore inbox, IOptions<CommsSettings> settings) : ControllerBase
    {
        private static readonly TimeSpan DefaultWait = TimeSpan.FromSeconds(30);
        private static readonly TimeSpan MaxWait = TimeSpan.FromSeconds(60);

        private readonly int _channelCount = settings.Value.Channels?.Count ?? 0;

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

            // Security (AB#700 review S1): an all-channels poll evicts acked rows across EVERY channel,
            // so with multiple channels sharing the inbox one consumer could destroy another channel's
            // unread messages with an oversized cursor. Once >1 channel is configured, require an explicit
            // channelId. A single-channel deployment keeps the legacy all-channels behavior (null == its
            // only channel), so the existing consumer is unaffected.
            if (scopedChannel == null && _channelCount > 1)
            {
                return Problem(
                    detail: "channelId is required when more than one channel is configured.",
                    statusCode: 400);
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
