using System.Globalization;
using Comms.App.Abstractions;
using Comms.Dto;
using Comms.Models;
using Microsoft.EntityFrameworkCore;

namespace Comms.App.Data.Inbox
{
    // Durable EF/SQLite variant of the AB#363 inbound transport. Same cursor + eviction semantics as
    // InMemoryInboxStore, but the source of truth is the database so messages survive a process
    // restart and a parked poll on a fresh process still finds them.
    //
    // Lifetime is a SINGLETON consuming IDbContextFactory<InboxContext> (the correct EF idiom for a
    // singleton — an injected scoped DbContext would be a captive dependency). Each operation opens a
    // short-lived context from the factory. The cursor sequence lives in the DB (InboxSequenceRow),
    // not in process memory, so nothing in the singleton needs cross-request synchronization for
    // correctness.
    //
    // The in-process arrival TaskCompletionSource is a LATENCY OPTIMIZATION only: it wakes a parked
    // same-process poll the instant a message is enqueued. Correctness never depends on it — a missed
    // signal (e.g. a different process enqueued, or a restart) is covered by the 250ms poll fallback
    // and the DB read. The complete-and-replace-under-lock swap mirrors InMemoryInboxStore so a parked
    // poll observes a fresh, uncompleted TCS on its next loop instead of re-parking on a stale one.
    public sealed class SqliteInboxStore : IInboxStore
    {
        private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(250);

        private readonly IDbContextFactory<InboxContext> _contextFactory;
        private readonly TimeProvider _timeProvider;
        private readonly Lock _gate = new();
        private readonly SemaphoreSlim _enqueueLock = new(1, 1);

        private TaskCompletionSource _arrival =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public SqliteInboxStore(IDbContextFactory<InboxContext> contextFactory, TimeProvider timeProvider)
        {
            ArgumentNullException.ThrowIfNull(contextFactory);
            ArgumentNullException.ThrowIfNull(timeProvider);
            _contextFactory = contextFactory;
            _timeProvider = timeProvider;
        }

        public async Task EnqueueAsync(InboundMessage msg, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(msg);
            ct.ThrowIfCancellationRequested();

            var stamped = msg.ReceivedAtUtc == default
                ? msg with { ReceivedAtUtc = _timeProvider.GetUtcNow() }
                : msg;

            // Serialize enqueues so the read-increment-write of the persistent counter is atomic at
            // the application level instead of relying on SQLite's cross-transaction snapshot/lock
            // timing. Two concurrent deferred transactions could read the same LastSequence and
            // collide on the Sequence primary key; a process-level lock removes that hazard for the
            // single-instance v1 (a multi-instance deployment would also need BEGIN IMMEDIATE).
            await _enqueueLock.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                await using var context = await _contextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
                await using var transaction = await context.Database.BeginTransactionAsync(ct).ConfigureAwait(false);

                var counter = await context.Sequence
                    .FirstOrDefaultAsync(s => s.Id == 1, ct)
                    .ConfigureAwait(false);

                if (counter == null)
                {
                    counter = new InboxSequenceRow { Id = 1, LastSequence = 0 };
                    context.Sequence.Add(counter);
                }

                counter.LastSequence++;

                context.Messages.Add(new InboxRow
                {
                    Sequence = counter.LastSequence,
                    Id = stamped.Id,
                    RunId = stamped.RunId,
                    Kind = stamped.Kind,
                    Text = stamped.Text,
                    ReceivedAtUtc = stamped.ReceivedAtUtc,
                    MessageThreadId = stamped.MessageThreadId,
                    ChannelId = stamped.ChannelId,
                    RunShortId = stamped.RunShortId,
                });

                await context.SaveChangesAsync(ct).ConfigureAwait(false);
                await transaction.CommitAsync(ct).ConfigureAwait(false);
            }
            finally
            {
                _enqueueLock.Release();
            }

            Signal();
        }

        public Task<InboxPollResult> PollAsync(string afterCursor, TimeSpan maxWait, CancellationToken ct) =>
            PollAsync(afterCursor, channelId: null, maxWait, ct);

        public async Task<InboxPollResult> PollAsync(string afterCursor, string channelId, TimeSpan maxWait, CancellationToken ct)
        {
            var cursor = ParseCursor(afterCursor);
            var deadline = _timeProvider.GetUtcNow() + maxWait;

            while (true)
            {
                await using var context = await _contextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

                // Drop everything the consumer has acked (sequence <= cursor) before serving this poll,
                // keeping the table bounded to unacked messages. A blank/garbage cursor parses to 0 and
                // acks nothing, so first polls evict nothing.
                if (cursor > 0)
                {
                    var evict = context.Messages.Where(r => r.Sequence <= cursor);
                    if (channelId != null)
                    {
                        evict = evict.Where(r => r.ChannelId == channelId);
                    }

                    await evict.ExecuteDeleteAsync(ct).ConfigureAwait(false);
                }

                var query = context.Messages
                    .AsNoTracking()
                    .Where(r => r.Sequence > cursor);
                if (channelId != null)
                {
                    query = query.Where(r => r.ChannelId == channelId);
                }

                var rows = await query
                    .OrderBy(r => r.Sequence)
                    .ToListAsync(ct)
                    .ConfigureAwait(false);

                if (rows.Count > 0)
                {
                    var messages = rows.Select(ToMessage).ToList();
                    var maxSequence = rows[^1].Sequence;
                    return new InboxPollResult
                    {
                        Messages = messages,
                        NextCursor = maxSequence.ToString(CultureInfo.InvariantCulture),
                    };
                }

                var remaining = deadline - _timeProvider.GetUtcNow();
                if (remaining <= TimeSpan.Zero)
                {
                    return Empty(cursor);
                }

                Task arrival;
                lock (_gate)
                {
                    arrival = _arrival.Task;
                }

                using var delayCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                var step = remaining < PollInterval ? remaining : PollInterval;
                var delay = Task.Delay(step, _timeProvider, delayCts.Token);

                // VSTHRD003: _arrival is completed by EnqueueAsync (the producer), not this call.
                // RunContinuationsAsynchronously avoids the inline-continuation hazard the rule guards.
#pragma warning disable VSTHRD003
                var winner = await Task.WhenAny(arrival, delay).ConfigureAwait(false);
#pragma warning restore VSTHRD003
                if (winner == arrival)
                {
                    delayCts.Cancel();
                }

                ct.ThrowIfCancellationRequested();
            }
        }

        private void Signal()
        {
            TaskCompletionSource toSignal;
            lock (_gate)
            {
                // Swap the arrival signal so currently-parked polls observe a fresh, uncompleted TCS
                // on their next loop and don't immediately re-park against a stale completed one.
                toSignal = _arrival;
                _arrival = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            }

            toSignal.TrySetResult();
        }

        private static InboundMessage ToMessage(InboxRow row) => new()
        {
            Id = row.Id,
            RunId = row.RunId,
            Kind = row.Kind,
            Text = row.Text,
            ReceivedAtUtc = row.ReceivedAtUtc,
            MessageThreadId = row.MessageThreadId,
            ChannelId = row.ChannelId,
            RunShortId = row.RunShortId,
        };

        private static InboxPollResult Empty(long cursor) => new()
        {
            Messages = [],
            NextCursor = cursor.ToString(CultureInfo.InvariantCulture),
        };

        // A null/blank/garbage cursor reads as 0 (from the start); the receiver never has to
        // special-case "first poll".
        private static long ParseCursor(string afterCursor) =>
            long.TryParse(
                afterCursor,
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out var value) && value > 0
                ? value
                : 0L;
    }
}
