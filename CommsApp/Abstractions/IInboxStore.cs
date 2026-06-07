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
    }

    // Carries the messages plus the cursor the caller should pass as afterCursor on its next poll.
    // NextCursor advances even past a filtered/empty window so callers never re-fetch.
    public sealed record InboxPollResult
    {
        public required IReadOnlyList<InboundMessage> Messages { get; init; }
        public required string NextCursor { get; init; }
    }
}
