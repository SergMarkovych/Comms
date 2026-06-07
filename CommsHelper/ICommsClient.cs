using Comms.Dto;
using Comms.Models;

namespace Comms.Helper
{
    public interface ICommsClient
    {
        Task NotifyAsync(NotifyMessage msg, CancellationToken ct);

        Task<Answer> AskAsync(ApprovalRequest request, CancellationToken ct);

        // Single long-poll of the owner->AQueen inbox: GETs api/comms/inbox?after=<after>&wait=<PollWaitSeconds>
        // and returns the server's envelope (messages + next cursor). A 204 (no new messages within the wait
        // window) yields an empty result with the cursor unchanged. One poll per call — the CALLER loops,
        // feeding NextCursor back as after.
        Task<InboxPollResult> PollInboxAsync(string after, CancellationToken ct);
    }
}
