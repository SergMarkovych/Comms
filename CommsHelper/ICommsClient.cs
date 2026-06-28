using Comms.Dto;
using Comms.Messages;
using Comms.Models;

namespace Comms.Helper
{
    public interface ICommsClient
    {
        Task NotifyAsync(NotifyMessage msg, CancellationToken ct);

        Task<Result<int>> CreateTopicAsync(string runId, string name, CancellationToken ct);

        // Channel-scoped: create the topic in this channel's chat (null/empty => default channel).
        Task<Result<int>> CreateTopicAsync(string runId, string name, string channelId, CancellationToken ct);

        Task<Result> CloseTopicAsync(int messageThreadId, CancellationToken ct);

        // Channel-scoped close (null/empty => default channel).
        Task<Result> CloseTopicAsync(int messageThreadId, string channelId, CancellationToken ct);

        Task<Answer> AskAsync(ApprovalRequest request, CancellationToken ct);

        // Single long-poll of the owner->AQueen inbox: GETs api/comms/inbox?after=<after>&wait=<PollWaitSeconds>
        // and returns the server's envelope (messages + next cursor). A 204 (no new messages within the wait
        // window) yields an empty result with the cursor unchanged. One poll per call — the CALLER loops,
        // feeding NextCursor back as after.
        Task<InboxPollResult> PollInboxAsync(string after, CancellationToken ct);

        // Channel-scoped variant: polls only the given channel's inbound (and the server acks only that
        // channel's rows). A null channelId is equivalent to the overload above — all channels — so
        // existing single-channel consumers keep working unchanged.
        Task<InboxPollResult> PollInboxAsync(string after, string channelId, CancellationToken ct);
    }
}
