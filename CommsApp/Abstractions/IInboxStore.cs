using Comms.Dto;
using Comms.Models;

namespace Comms.App.Abstractions
{
    // The owner->AQueen inbound transport (ADR-0007). The Telegram receiver enqueues owner
    // messages; AQueenApp long-polls PollAsync for new ones. Cursor semantics: messages carry a
    // monotonic sequence assigned on enqueue. PollAsync returns only messages sequenced strictly
    // after the cursor, in FIFO (sequence) order; an empty/unknown cursor means "from the start".
    // The returned messages' cursor token is exposed via NextCursor so the caller can resume.
    public interface IInboxStore
    {
        Task EnqueueAsync(InboundMessage msg, CancellationToken ct);

        // Returns messages strictly newer than afterCursor. If none are available it long-polls
        // up to maxWait for the first arrival (mirrors the approval-answer wait in ApprovalEngine);
        // returns an empty list when the wait elapses with nothing new.
        Task<InboxPollResult> PollAsync(string afterCursor, TimeSpan maxWait, CancellationToken ct);

        // Channel-scoped poll: when channelId is non-null, only messages stamped with that channel are
        // returned AND only that channel's acked rows are evicted, so independent per-channel consumers
        // never evict one another's unread messages. A null channelId polls across all channels — the
        // backward-compatible behavior used by the single legacy consumer (do not mix the two on one
        // inbox: an all-channels ack evicts rows a per-channel consumer has not yet read).
        Task<InboxPollResult> PollAsync(string afterCursor, string channelId, TimeSpan maxWait, CancellationToken ct);
    }
}
