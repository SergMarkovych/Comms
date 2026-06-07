using Comms.Models;

namespace Comms.Dto
{
    // The owner->AQueen inbound poll envelope (ADR-0007, AB#363). The server returns this on a 200
    // from GET api/comms/inbox; CommsHelper deserializes it client-side. Shared in CommsTypes so both
    // sides agree on the wire shape, mirroring how Answer / CreatedRequestDto are shared.
    //
    // Carries the messages plus the cursor the caller should pass as afterCursor on its next poll.
    // NextCursor advances even past a filtered/empty window so callers never re-fetch.
    public sealed record InboxPollResult
    {
        public required IReadOnlyList<InboundMessage> Messages { get; init; }
        public required string NextCursor { get; init; }
    }
}
