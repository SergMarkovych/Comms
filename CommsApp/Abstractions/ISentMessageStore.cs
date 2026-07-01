using Comms.Models;

namespace Comms.App.Abstractions
{
    public interface ISentMessageStore
    {
        Task RecordAsync(SentMessage sent, CancellationToken ct);

        Task<IReadOnlyList<SentMessage>> ReadAsync(string channelId, CancellationToken ct);

        Task<IReadOnlyList<SentMessage>> ReadAsync(string channelId, int limit, CancellationToken ct);
    }
}
