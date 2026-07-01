using Comms.App.Abstractions;
using Comms.Models;
using Microsoft.EntityFrameworkCore;

namespace Comms.App.Data.Sent
{
    public sealed class SqliteSentMessageStore : ISentMessageStore
    {
        private readonly IDbContextFactory<SentMessageContext> _contextFactory;
        private readonly TimeProvider _timeProvider;

        public SqliteSentMessageStore(IDbContextFactory<SentMessageContext> contextFactory, TimeProvider timeProvider)
        {
            ArgumentNullException.ThrowIfNull(contextFactory);
            ArgumentNullException.ThrowIfNull(timeProvider);
            _contextFactory = contextFactory;
            _timeProvider = timeProvider;
        }

        public async Task RecordAsync(SentMessage sent, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(sent);
            ct.ThrowIfCancellationRequested();

            var stampedAt = sent.SentAt == default ? _timeProvider.GetUtcNow() : sent.SentAt;

            await using var context = await _contextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

            context.Messages.Add(new SentMessageRow
            {
                Id = Guid.NewGuid(),
                MessageId = sent.MessageId,
                ChatId = sent.ChatId,
                ChannelId = sent.ChannelId,
                Text = sent.Text,
                SentAt = stampedAt,
            });

            await context.SaveChangesAsync(ct).ConfigureAwait(false);
        }

        public Task<IReadOnlyList<SentMessage>> ReadAsync(string channelId, CancellationToken ct) =>
            ReadAsync(channelId, SentMessageReadDefaults.Limit, ct);

        public async Task<IReadOnlyList<SentMessage>> ReadAsync(string channelId, int limit, CancellationToken ct)
        {
            await using var context = await _contextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

            var query = context.Messages.AsNoTracking();
            if (channelId != null)
            {
                query = query.Where(r => r.ChannelId == channelId);
            }

            var rows = await query
                .ToListAsync(ct)
                .ConfigureAwait(false);

            return rows
                .OrderByDescending(r => r.SentAt)
                .ThenByDescending(r => r.MessageId)
                .Take(limit)
                .Select(ToMessage)
                .ToList();
        }

        private static SentMessage ToMessage(SentMessageRow row) => new()
        {
            MessageId = row.MessageId,
            ChatId = row.ChatId,
            ChannelId = row.ChannelId,
            Text = row.Text,
            SentAt = row.SentAt,
        };
    }
}
