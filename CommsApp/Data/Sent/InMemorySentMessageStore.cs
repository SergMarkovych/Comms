using Comms.App.Abstractions;
using Comms.Models;

namespace Comms.App.Data.Sent
{
    public sealed class InMemorySentMessageStore(TimeProvider timeProvider) : ISentMessageStore
    {
        private readonly List<SentMessage> _messages = [];
        private readonly Lock _gate = new();

        public Task RecordAsync(SentMessage sent, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(sent);
            ct.ThrowIfCancellationRequested();

            var stamped = sent.SentAt == default
                ? sent with { SentAt = timeProvider.GetUtcNow() }
                : sent;

            lock (_gate)
            {
                _messages.Add(stamped);
            }

            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<SentMessage>> ReadAsync(string channelId, CancellationToken ct) =>
            ReadAsync(channelId, SentMessageReadDefaults.Limit, ct);

        public Task<IReadOnlyList<SentMessage>> ReadAsync(string channelId, int limit, CancellationToken ct)
        {
            lock (_gate)
            {
                IReadOnlyList<SentMessage> result = _messages
                    .Where(m => channelId == null
                        || string.Equals(m.ChannelId, channelId, StringComparison.Ordinal))
                    .OrderByDescending(m => m.SentAt)
                    .ThenByDescending(m => m.MessageId)
                    .Take(limit)
                    .ToList();

                return Task.FromResult(result);
            }
        }
    }
}
