using System.Collections.Concurrent;
using Comms.App.Abstractions;
using Comms.Dto;
using Comms.Models;

namespace Comms.App.Data.Inbox
{
    // In-memory v1 of the AB#363 inbound transport. Chosen over a durable EF store to match the
    // sibling wait/notify pattern: ApprovalEngine already keeps its long-poll waiters in-process
    // (TaskCompletionSource registry, the durable row only resilience-backs the approval state
    // machine). The inbox is transport-only for v1; a durable DbSet is the documented upgrade
    // (mirrors how StoreServicesExtensions defers the Shared store) and is registered behind the
    // IInboxStore interface so the swap is a one-line DI change. Retention is bounded by evicting
    // acked messages on each poll (see EvictThrough), so the store holds only unacked messages.
    //
    // Registered as a singleton: the cursor sequence and the new-message signal must be shared
    // across requests, exactly as InMemoryPendingRequestStore is a singleton.
    public sealed class InMemoryInboxStore(TimeProvider timeProvider) : IInboxStore
    {
        private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(250);

        // Sequence -> message, kept ordered for FIFO range scans. Guarded by _gate for the
        // compound assign-sequence-then-store and signal-completion operations.
        private readonly SortedDictionary<long, InboundMessage> _bySequence = new();
        private readonly Lock _gate = new();

        private long _lastSequence;

        // Completed and replaced whenever a message arrives; awaiters race it against a delay so a
        // newly enqueued message wakes a parked poll immediately (no busy spin).
        private TaskCompletionSource _arrival =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task EnqueueAsync(InboundMessage msg, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(msg);
            ct.ThrowIfCancellationRequested();

            var stamped = msg.ReceivedAtUtc == default
                ? msg with { ReceivedAtUtc = timeProvider.GetUtcNow() }
                : msg;

            TaskCompletionSource toSignal;
            lock (_gate)
            {
                var sequence = ++_lastSequence;
                _bySequence[sequence] = stamped;

                // Swap the arrival signal so currently-parked polls observe a fresh, uncompleted
                // TCS on their next loop and don't immediately re-park against a stale completed one.
                toSignal = _arrival;
                _arrival = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            }

            toSignal.TrySetResult();
            return Task.CompletedTask;
        }

        public async Task<InboxPollResult> PollAsync(string afterCursor, TimeSpan maxWait, CancellationToken ct)
        {
            var cursor = ParseCursor(afterCursor);

            // Drop everything the consumer has acked (sequence <= cursor) before serving this poll,
            // keeping the in-memory store bounded to unacked messages instead of the process lifetime.
            EvictThrough(cursor);

            var deadline = timeProvider.GetUtcNow() + maxWait;

            while (true)
            {
                if (TryReadAfter(cursor, out var result))
                {
                    return result;
                }

                var remaining = deadline - timeProvider.GetUtcNow();
                if (remaining <= TimeSpan.Zero)
                {
                    return Empty(cursor);
                }

                Task arrival;
                lock (_gate)
                {
                    // Re-check under the gate: a message may have landed between the read above and
                    // here. If so, loop and serve it instead of parking against the new signal.
                    if (_lastSequence > cursor)
                    {
                        continue;
                    }

                    arrival = _arrival.Task;
                }

                using var delayCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                var step = remaining < PollInterval ? remaining : PollInterval;
                var delay = Task.Delay(step, timeProvider, delayCts.Token);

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

        private bool TryReadAfter(long cursor, out InboxPollResult result)
        {
            lock (_gate)
            {
                if (_lastSequence <= cursor)
                {
                    result = null;
                    return false;
                }

                var messages = new List<InboundMessage>();
                long maxSeen = cursor;
                foreach (var (sequence, message) in _bySequence)
                {
                    if (sequence <= cursor)
                    {
                        continue;
                    }

                    messages.Add(message);
                    maxSeen = sequence;
                }

                result = new InboxPollResult
                {
                    Messages = messages,
                    NextCursor = maxSeen.ToString(System.Globalization.CultureInfo.InvariantCulture),
                };
                return true;
            }
        }

        // The supplied poll cursor is the consumer's consumed-watermark: by asking for messages
        // strictly after it, the single forward-only ADR-0007 consumer (AQueenApp) implicitly acks
        // everything at or below it. Removing those bounds the store to unacked messages. Entries
        // above the cursor are retained for at-least-once redelivery until a later poll moves past
        // them. (A blank/garbage cursor parses to 0 and acks nothing, so first polls evict nothing.)
        private void EvictThrough(long cursor)
        {
            if (cursor <= 0)
            {
                return;
            }

            lock (_gate)
            {
                List<long> acked = null;
                foreach (var sequence in _bySequence.Keys)
                {
                    if (sequence > cursor)
                    {
                        // Keys enumerate ascending; nothing further qualifies.
                        break;
                    }

                    (acked ??= new List<long>()).Add(sequence);
                }

                if (acked == null)
                {
                    return;
                }

                foreach (var sequence in acked)
                {
                    _bySequence.Remove(sequence);
                }
            }
        }

        // Test hook: count of retained (unacked) messages. The store is bounded to this; a healthy
        // forward-only consumer keeps it near zero.
        internal int PendingCount
        {
            get
            {
                lock (_gate)
                {
                    return _bySequence.Count;
                }
            }
        }

        private static InboxPollResult Empty(long cursor) => new()
        {
            Messages = [],
            NextCursor = cursor.ToString(System.Globalization.CultureInfo.InvariantCulture),
        };

        // A null/blank/garbage cursor reads as 0 (from the start); the receiver never has to
        // special-case "first poll".
        private static long ParseCursor(string afterCursor) =>
            long.TryParse(
                afterCursor,
                System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture,
                out var value) && value > 0
                ? value
                : 0L;
    }
}
