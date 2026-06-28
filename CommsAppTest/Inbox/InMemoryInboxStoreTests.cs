using Comms.App.Abstractions;
using Comms.App.Data.Inbox;
using Comms.Models;
using Comms.Tests.Store;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Comms.Tests.Inbox
{
    [TestClass]
    public class InMemoryInboxStoreTests
    {
        private static readonly TimeSpan ShortWait = TimeSpan.FromMilliseconds(200);

        private FixedTimeProvider _time;
        private IInboxStore _store;

        [TestInitialize]
        public void Initialize()
        {
            _time = new FixedTimeProvider(new DateTimeOffset(2026, 6, 6, 12, 0, 0, TimeSpan.Zero));
            _store = new InMemoryInboxStore(_time);
        }

        [TestMethod]
        public async Task Enqueue_ThenPollFromStart_ReturnsTheMessage()
        {
            // Retrieve
            var message = Goal("run-1", "ship the build");

            // Capture
            await _store.EnqueueAsync(message, CancellationToken.None).ConfigureAwait(false);

            // Action
            var result = await _store.PollAsync(afterCursor: null, ShortWait, CancellationToken.None)
                .ConfigureAwait(false);

            // Assert
            Assert.AreEqual(1, result.Messages.Count, "A freshly enqueued message should be returned.");
            Assert.AreEqual(message.Id, result.Messages[0].Id, "The polled message id should match.");
            Assert.AreEqual("run-1", result.Messages[0].RunId, "RunId should round-trip.");
            Assert.AreEqual(InboundKind.Goal, result.Messages[0].Kind, "Kind should round-trip.");
            Assert.AreEqual("ship the build", result.Messages[0].Text, "Text should round-trip.");
        }

        [TestMethod]
        public async Task Poll_AfterCursor_ReturnsOnlyNewerMessages()
        {
            // Retrieve / Capture
            await _store.EnqueueAsync(Goal("run-1", "first"), CancellationToken.None).ConfigureAwait(false);
            var firstPoll = await _store.PollAsync(null, ShortWait, CancellationToken.None).ConfigureAwait(false);

            await _store.EnqueueAsync(Answer("run-1", "second"), CancellationToken.None).ConfigureAwait(false);
            await _store.EnqueueAsync(Control("run-1", "third"), CancellationToken.None).ConfigureAwait(false);

            // Action: poll from the cursor returned by the first read
            var result = await _store.PollAsync(firstPoll.NextCursor, ShortWait, CancellationToken.None)
                .ConfigureAwait(false);

            // Assert: only the two enqueued after the cursor, in order, not "first"
            Assert.AreEqual(2, result.Messages.Count, "Only messages newer than the cursor should return.");
            Assert.AreEqual("second", result.Messages[0].Text, "First newer message should be 'second'.");
            Assert.AreEqual("third", result.Messages[1].Text, "Second newer message should be 'third'.");
            CollectionAssert.DoesNotContain(
                result.Messages.Select(m => m.Text).ToList(),
                "first",
                "The pre-cursor message must not be re-delivered.");
        }

        [TestMethod]
        public async Task ChannelScopedPoll_ReturnsOnlyThatChannelsMessages()
        {
            await _store.EnqueueAsync(GoalOn("project-a", "a1"), CancellationToken.None).ConfigureAwait(false);
            await _store.EnqueueAsync(GoalOn("project-b", "b1"), CancellationToken.None).ConfigureAwait(false);
            await _store.EnqueueAsync(GoalOn("project-a", "a2"), CancellationToken.None).ConfigureAwait(false);

            var result = await _store.PollAsync(null, "project-a", ShortWait, CancellationToken.None)
                .ConfigureAwait(false);

            CollectionAssert.AreEqual(
                new[] { "a1", "a2" },
                result.Messages.Select(m => m.Text).ToList(),
                "A channel-scoped poll must return only that channel's messages, in order.");
        }

        [TestMethod]
        public async Task NullChannelPoll_ReturnsAllChannels()
        {
            await _store.EnqueueAsync(GoalOn("project-a", "a1"), CancellationToken.None).ConfigureAwait(false);
            await _store.EnqueueAsync(GoalOn("project-b", "b1"), CancellationToken.None).ConfigureAwait(false);

            var result = await _store.PollAsync(null, channelId: null, ShortWait, CancellationToken.None)
                .ConfigureAwait(false);

            Assert.AreEqual(2, result.Messages.Count,
                "A null channelId polls all channels (option A backward-compat).");
        }

        [TestMethod]
        public async Task ChannelAck_DoesNotEvictOtherChannelsUnreadRows()
        {
            // seq1 a1(A), seq2 b1(B), seq3 a2(A). Channel A reads through seq3 and acks it.
            await _store.EnqueueAsync(GoalOn("project-a", "a1"), CancellationToken.None).ConfigureAwait(false);
            await _store.EnqueueAsync(GoalOn("project-b", "b1"), CancellationToken.None).ConfigureAwait(false);
            await _store.EnqueueAsync(GoalOn("project-a", "a2"), CancellationToken.None).ConfigureAwait(false);

            var aRead = await _store.PollAsync(null, "project-a", ShortWait, CancellationToken.None)
                .ConfigureAwait(false);
            // This ack must NOT evict B's unread seq2, even though seq2 <= A's cursor (seq3). Zero wait:
            // channel A has nothing new, and the frozen test clock cannot complete a real wait.
            await _store.PollAsync(aRead.NextCursor, "project-a", TimeSpan.Zero, CancellationToken.None)
                .ConfigureAwait(false);

            var bRead = await _store.PollAsync(null, "project-b", ShortWait, CancellationToken.None)
                .ConfigureAwait(false);

            CollectionAssert.AreEqual(
                new[] { "b1" },
                bRead.Messages.Select(m => m.Text).ToList(),
                "Channel B's unread message must survive channel A acking past its global sequence.");
        }

        [TestMethod]
        public async Task ChannelScopedPoll_IgnoresOtherChannelsMessages_ReturnsEmpty()
        {
            // Channel A must not see channel B's message. (The wait-path re-check that keeps a
            // channel-scoped poll from busy-looping on another channel's newer sequence is a CPU
            // property, not a result property — under the frozen test clock a >0 wait can't be
            // exercised deterministically, so this asserts the filter with Zero wait.)
            await _store.EnqueueAsync(GoalOn("project-b", "b1"), CancellationToken.None).ConfigureAwait(false);

            var result = await _store.PollAsync(null, "project-a", TimeSpan.Zero, CancellationToken.None)
                .ConfigureAwait(false);

            Assert.AreEqual(0, result.Messages.Count,
                "Polling channel A returns empty when only channel B has messages.");
        }

        [TestMethod]
        public async Task NullChannelRow_ReturnedOnlyByAllChannelsPoll()
        {
            // A row with no channel (legacy/pre-upgrade) is matched ONLY by an all-channels poll,
            // never by a concrete-channel poll — locks the corrected ChannelId semantics.
            await _store.EnqueueAsync(GoalOn(null, "legacy"), CancellationToken.None).ConfigureAwait(false);

            var scoped = await _store.PollAsync(null, "project-a", TimeSpan.Zero, CancellationToken.None)
                .ConfigureAwait(false);
            Assert.AreEqual(0, scoped.Messages.Count,
                "A concrete-channel poll must not return a null-channel row.");

            var all = await _store.PollAsync(null, channelId: null, TimeSpan.Zero, CancellationToken.None)
                .ConfigureAwait(false);
            Assert.AreEqual(1, all.Messages.Count, "An all-channels poll returns the null-channel row.");
        }

        private static InboundMessage GoalOn(string channelId, string text) => new()
        {
            RunId = "run-" + text,
            Kind = InboundKind.Goal,
            Text = text,
            ChannelId = channelId,
        };

        [TestMethod]
        public async Task Poll_EmptyInbox_WithinWait_ReturnsEmptyAndPreservesCursor()
        {
            // Action: poll an empty inbox with a tiny (effectively zero) wait
            var result = await _store.PollAsync(afterCursor: "0", TimeSpan.Zero, CancellationToken.None)
                .ConfigureAwait(false);

            // Assert
            Assert.AreEqual(0, result.Messages.Count, "Empty inbox should return no messages.");
            Assert.AreEqual("0", result.NextCursor, "Cursor should be preserved when nothing is delivered.");
        }

        [TestMethod]
        public async Task Poll_PreservesFifoOrdering_AcrossManyEnqueues()
        {
            // Capture: enqueue in a known order
            var texts = new[] { "a", "b", "c", "d", "e" };
            foreach (var text in texts)
            {
                await _store.EnqueueAsync(Goal("run-9", text), CancellationToken.None).ConfigureAwait(false);
            }

            // Action: drain from the start
            var result = await _store.PollAsync(null, ShortWait, CancellationToken.None).ConfigureAwait(false);

            // Assert: identical order, no gaps
            CollectionAssert.AreEqual(
                texts,
                result.Messages.Select(m => m.Text).ToArray(),
                "Messages should be delivered in FIFO enqueue order.");
        }

        [TestMethod]
        public async Task Poll_ParkedThenEnqueue_WakesAndReturnsTheMessage()
        {
            // Action: start a poll against an empty inbox with real wait, then enqueue concurrently.
            var pollTask = _store.PollAsync(afterCursor: "0", TimeSpan.FromSeconds(5), CancellationToken.None);

            await _store.EnqueueAsync(Goal("run-1", "late arrival"), CancellationToken.None).ConfigureAwait(false);

            var result = await pollTask.ConfigureAwait(false);

            // Assert: the parked poll observed the message rather than timing out empty.
            Assert.AreEqual(1, result.Messages.Count, "A message enqueued during the wait should wake the poll.");
            Assert.AreEqual("late arrival", result.Messages[0].Text, "The awaited message should be delivered.");
        }

        [TestMethod]
        public async Task Poll_AfterAckingCursor_EvictsAckedMessagesToBoundMemory()
        {
            // Capture: three messages, then drain them from the start.
            await _store.EnqueueAsync(Goal("run-1", "a"), CancellationToken.None).ConfigureAwait(false);
            await _store.EnqueueAsync(Goal("run-1", "b"), CancellationToken.None).ConfigureAwait(false);
            await _store.EnqueueAsync(Goal("run-1", "c"), CancellationToken.None).ConfigureAwait(false);
            var drained = await _store.PollAsync(null, ShortWait, CancellationToken.None).ConfigureAwait(false);

            // Action: poll again at the drained cursor — the consumer thereby acks all three.
            await _store.PollAsync(drained.NextCursor, TimeSpan.Zero, CancellationToken.None).ConfigureAwait(false);

            // Assert: messages at or below the polled cursor are evicted, so nothing is retained.
            Assert.AreEqual(
                0,
                ((InMemoryInboxStore)_store).PendingCount,
                "Acked messages should be evicted, leaving the store bounded and empty.");
        }

        [TestMethod]
        public async Task Poll_AtPartialCursor_RetainsUnackedMessages()
        {
            // Capture: three messages (sequences 1..3).
            await _store.EnqueueAsync(Goal("run-1", "a"), CancellationToken.None).ConfigureAwait(false);
            await _store.EnqueueAsync(Goal("run-1", "b"), CancellationToken.None).ConfigureAwait(false);
            await _store.EnqueueAsync(Goal("run-1", "c"), CancellationToken.None).ConfigureAwait(false);

            // Action: poll acking only sequence 1; sequences 2 and 3 remain unacked.
            var result = await _store.PollAsync("1", ShortWait, CancellationToken.None).ConfigureAwait(false);

            // Assert: the two unacked messages are still delivered and still retained for redelivery.
            Assert.AreEqual(2, result.Messages.Count, "Messages newer than the cursor should still be delivered.");
            Assert.AreEqual(
                2,
                ((InMemoryInboxStore)_store).PendingCount,
                "Only the acked message (seq 1) should be evicted; unacked messages are retained.");
        }

        [TestMethod]
        public async Task Enqueue_ThenPoll_RoundTripsMessageThreadId()
        {
            // Retrieve
            var withThread = new InboundMessage
            {
                RunId = "run-1",
                Kind = InboundKind.Answer,
                Text = "yes",
                MessageThreadId = 12345,
            };
            var withoutThread = Goal("run-2", "fresh start");

            // Capture
            await _store.EnqueueAsync(withThread, CancellationToken.None).ConfigureAwait(false);
            await _store.EnqueueAsync(withoutThread, CancellationToken.None).ConfigureAwait(false);

            // Action
            var result = await _store.PollAsync(afterCursor: null, ShortWait, CancellationToken.None)
                .ConfigureAwait(false);

            // Assert
            Assert.AreEqual(2, result.Messages.Count, "Both enqueued messages should be returned.");
            Assert.AreEqual(12345, result.Messages[0].MessageThreadId,
                "An explicit MessageThreadId must round-trip through enqueue->poll.");
            Assert.IsNull(result.Messages[1].MessageThreadId,
                "A message enqueued without a thread id must poll back as null.");
        }

        private static InboundMessage Goal(string runId, string text) =>
            new() { RunId = runId, Kind = InboundKind.Goal, Text = text };

        private static InboundMessage Answer(string runId, string text) =>
            new() { RunId = runId, Kind = InboundKind.Answer, Text = text };

        private static InboundMessage Control(string runId, string text) =>
            new() { RunId = runId, Kind = InboundKind.Control, Text = text };
    }
}
