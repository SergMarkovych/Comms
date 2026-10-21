using Comms.App.Abstractions;
using Comms.App.Data.Inbox;
using Comms.Models;
using Comms.Tests.Store;
using Microsoft.EntityFrameworkCore;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Comms.Tests.Inbox
{
    [TestClass]
    public class SqliteInboxStoreTests
    {
        private FixedTimeProvider _time;
        private string _dbPath;
        private string _connectionString;

        [TestInitialize]
        public void Initialize()
        {
            _time = new FixedTimeProvider(new DateTimeOffset(2026, 5, 28, 12, 0, 0, TimeSpan.Zero));
            _dbPath = Path.Combine(Path.GetTempPath(), $"comms-inbox-{Guid.NewGuid():N}.db");
            _connectionString = $"Data Source={_dbPath}";

            using var context = NewContext();
            context.Database.EnsureCreated();

            // Mirror production (Program.cs) so concurrent reader/writer tests don't trip the
            // rollback-journal's exclusive lock; WAL persists in the db file once set.
            context.Database.ExecuteSqlRaw("PRAGMA journal_mode=WAL;");
        }

        [TestCleanup]
        public void Cleanup()
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (File.Exists(_dbPath))
            {
                File.Delete(_dbPath);
            }
        }

        private InboxContext NewContext()
        {
            var options = new DbContextOptionsBuilder<InboxContext>()
                .UseSqlite(_connectionString)
                .Options;
            return new InboxContext(options);
        }

        private IInboxStore NewStore()
        {
            return new SqliteInboxStore(new TestContextFactory(_connectionString), _time);
        }

        private static InboundMessage Message(string runId, InboundKind kind, string text)
        {
            return new InboundMessage
            {
                RunId = runId,
                Kind = kind,
                Text = text,
            };
        }

        private static readonly TimeSpan NoWait = TimeSpan.Zero;

        [TestMethod]
        public async Task EnqueueThenPollFromStart_ReturnsMessage_FieldsRoundTrip()
        {
            var store = NewStore();
            var msg = Message("run-1", InboundKind.Goal, "ship it");

            await store.EnqueueAsync(msg, CancellationToken.None).ConfigureAwait(false);

            var result = await store.PollAsync(null, NoWait, CancellationToken.None).ConfigureAwait(false);

            Assert.AreEqual(1, result.Messages.Count, "Poll from start should return the one enqueued message.");
            var returned = result.Messages[0];
            Assert.AreEqual(msg.Id, returned.Id, "Id should round-trip.");
            Assert.AreEqual("run-1", returned.RunId, "RunId should round-trip.");
            Assert.AreEqual(InboundKind.Goal, returned.Kind, "Kind should round-trip.");
            Assert.AreEqual("ship it", returned.Text, "Text should round-trip.");
            Assert.AreEqual("1", result.NextCursor, "First message gets sequence 1.");
        }

        [TestMethod]
        public async Task PollAfterCursor_ReturnsOnlyNewer_InFifoOrder()
        {
            var store = NewStore();
            await store.EnqueueAsync(Message("r", InboundKind.Goal, "first"), CancellationToken.None).ConfigureAwait(false);
            await store.EnqueueAsync(Message("r", InboundKind.Answer, "second"), CancellationToken.None).ConfigureAwait(false);
            await store.EnqueueAsync(Message("r", InboundKind.Control, "third"), CancellationToken.None).ConfigureAwait(false);

            var result = await store.PollAsync("1", NoWait, CancellationToken.None).ConfigureAwait(false);

            Assert.AreEqual(2, result.Messages.Count, "Only messages after cursor 1 should be returned.");
            Assert.AreEqual("second", result.Messages[0].Text, "FIFO: sequence 2 comes first.");
            Assert.AreEqual("third", result.Messages[1].Text, "FIFO: sequence 3 comes second.");
            Assert.AreEqual("3", result.NextCursor, "NextCursor is the max returned sequence.");
        }

        [TestMethod]
        public async Task AckingCursor_EvictsAckedRows()
        {
            var store = NewStore();
            await store.EnqueueAsync(Message("r", InboundKind.Goal, "a"), CancellationToken.None).ConfigureAwait(false);
            await store.EnqueueAsync(Message("r", InboundKind.Goal, "b"), CancellationToken.None).ConfigureAwait(false);

            // Polling with cursor=2 acks both rows; the next poll's eviction pass removes them.
            await store.PollAsync("2", NoWait, CancellationToken.None).ConfigureAwait(false);

            using var ctx = NewContext();
            var retained = await ctx.Messages.CountAsync().ConfigureAwait(false);
            Assert.AreEqual(0, retained, "Acking through the highest sequence should evict every message row.");
        }

        [TestMethod]
        public async Task PartialCursor_RetainsUnackedRows()
        {
            var store = NewStore();
            await store.EnqueueAsync(Message("r", InboundKind.Goal, "a"), CancellationToken.None).ConfigureAwait(false);
            await store.EnqueueAsync(Message("r", InboundKind.Goal, "b"), CancellationToken.None).ConfigureAwait(false);
            await store.EnqueueAsync(Message("r", InboundKind.Goal, "c"), CancellationToken.None).ConfigureAwait(false);

            var result = await store.PollAsync("1", NoWait, CancellationToken.None).ConfigureAwait(false);

            Assert.AreEqual(2, result.Messages.Count, "Cursor 1 acks one row, returns the other two.");
            Assert.AreEqual("b", result.Messages[0].Text, "Remaining messages keep FIFO order.");
            Assert.AreEqual("c", result.Messages[1].Text, "Remaining messages keep FIFO order.");

            using var ctx = NewContext();
            var retained = await ctx.Messages.CountAsync().ConfigureAwait(false);
            Assert.AreEqual(2, retained, "Only the acked row (sequence 1) should be evicted; two remain.");
        }

        [TestMethod]
        public async Task PersistsAcrossSeparateStoreAndFactoryInstances()
        {
            var writer = NewStore();
            var msg = Message("run-x", InboundKind.Answer, "durable");
            await writer.EnqueueAsync(msg, CancellationToken.None).ConfigureAwait(false);

            // A brand-new store + factory over the same db file proves the row survives the writer.
            var reader = NewStore();
            var result = await reader.PollAsync(null, NoWait, CancellationToken.None).ConfigureAwait(false);

            Assert.AreEqual(1, result.Messages.Count, "Enqueued message should survive into a fresh store instance.");
            Assert.AreEqual(msg.Id, result.Messages[0].Id, "Durable message id should match.");
            Assert.AreEqual("durable", result.Messages[0].Text, "Durable payload should match.");
        }

        [TestMethod]
        public async Task SequenceMonotonicAcrossEviction_NewMessageNotSkipped()
        {
            var store = NewStore();
            await store.EnqueueAsync(Message("r", InboundKind.Goal, "1"), CancellationToken.None).ConfigureAwait(false);
            await store.EnqueueAsync(Message("r", InboundKind.Goal, "2"), CancellationToken.None).ConfigureAwait(false);
            await store.EnqueueAsync(Message("r", InboundKind.Goal, "3"), CancellationToken.None).ConfigureAwait(false);

            // Ack all three (cursor=3). The next eviction pass empties the message table.
            await store.PollAsync("3", NoWait, CancellationToken.None).ConfigureAwait(false);

            using (var ctx = NewContext())
            {
                Assert.AreEqual(0, await ctx.Messages.CountAsync().ConfigureAwait(false),
                    "Precondition: all rows evicted before the regression check.");
            }

            await store.EnqueueAsync(Message("r", InboundKind.Goal, "fourth"), CancellationToken.None).ConfigureAwait(false);

            // The consumer still holds cursor=3. If the sequence had reset to rowid-style 1, this poll
            // would see sequence 1 <= 3, evict it, and return nothing — silent message loss.
            var result = await store.PollAsync("3", NoWait, CancellationToken.None).ConfigureAwait(false);

            Assert.AreEqual(1, result.Messages.Count,
                "New message after full eviction must be visible to a consumer holding the old cursor.");
            Assert.AreEqual("fourth", result.Messages[0].Text, "The reissued message must be the new one.");
            Assert.AreEqual("4", result.NextCursor, "Sequence must continue at 4, not reset.");
        }

        [TestMethod]
        public async Task SequenceContinuesAcrossRestart()
        {
            var first = NewStore();
            await first.EnqueueAsync(Message("r", InboundKind.Goal, "before"), CancellationToken.None).ConfigureAwait(false);

            var beforeResult = await first.PollAsync(null, NoWait, CancellationToken.None).ConfigureAwait(false);
            var sequenceBefore = long.Parse(beforeResult.NextCursor, System.Globalization.CultureInfo.InvariantCulture);

            // Simulate a restart: a fresh store + factory over the same db file. The persistent counter
            // must keep climbing rather than resetting.
            var afterRestart = NewStore();
            await afterRestart.EnqueueAsync(Message("r", InboundKind.Goal, "after"), CancellationToken.None).ConfigureAwait(false);

            var afterResult = await afterRestart.PollAsync(
                sequenceBefore.ToString(System.Globalization.CultureInfo.InvariantCulture),
                NoWait,
                CancellationToken.None).ConfigureAwait(false);

            Assert.AreEqual(1, afterResult.Messages.Count, "The post-restart message should be the only one after the old cursor.");
            Assert.AreEqual("after", afterResult.Messages[0].Text, "Post-restart message should round-trip.");
            Assert.AreEqual(sequenceBefore + 1, long.Parse(afterResult.NextCursor, System.Globalization.CultureInfo.InvariantCulture),
                "Sequence must continue at N+1 across a restart, not reset.");
        }

        [TestMethod]
        public async Task ConcurrentEnqueues_AllPersistWithDistinctSequences()
        {
            var store = NewStore();
            const int count = 20;

            // Fire all enqueues at once. Without the enqueue lock these race the persistent counter
            // and collide on the Sequence primary key, dropping messages.
            var tasks = new List<Task>(count);
            for (var i = 0; i < count; i++)
            {
                var text = "m" + i.ToString(System.Globalization.CultureInfo.InvariantCulture);
                tasks.Add(store.EnqueueAsync(Message("r", InboundKind.Goal, text), CancellationToken.None));
            }

            await Task.WhenAll(tasks).ConfigureAwait(false);

            var result = await store.PollAsync("0", NoWait, CancellationToken.None).ConfigureAwait(false);

            Assert.AreEqual(count, result.Messages.Count,
                "Every concurrent enqueue must persist; none dropped to a PK collision or lock error.");
            Assert.AreEqual(
                count.ToString(System.Globalization.CultureInfo.InvariantCulture),
                result.NextCursor,
                "Concurrent enqueues must get contiguous sequences 1..N with no reuse.");
        }

        [TestMethod]
        public async Task EnqueueThenPoll_RoundTripsMessageThreadId()
        {
            var store = NewStore();
            var withThread = new InboundMessage
            {
                RunId = "run-1",
                Kind = InboundKind.Answer,
                Text = "yes",
                MessageThreadId = 12345,
            };
            var withoutThread = Message("run-2", InboundKind.Goal, "fresh start");

            await store.EnqueueAsync(withThread, CancellationToken.None).ConfigureAwait(false);
            await store.EnqueueAsync(withoutThread, CancellationToken.None).ConfigureAwait(false);

            var result = await store.PollAsync(null, NoWait, CancellationToken.None).ConfigureAwait(false);

            Assert.AreEqual(2, result.Messages.Count, "Both enqueued messages should be returned.");
            Assert.AreEqual(12345, result.Messages[0].MessageThreadId,
                "An explicit MessageThreadId must persist and round-trip through the SQLite store.");
            Assert.IsNull(result.Messages[1].MessageThreadId,
                "A message persisted without a thread id must poll back as null.");
        }

        [TestMethod]
        public async Task EnqueueThenPoll_RoundTripsRunShortId()
        {
            var store = NewStore();
            var withShortId = new InboundMessage
            {
                RunId = "run-1",
                Kind = InboundKind.Answer,
                Text = "01K2ABCD use option two",
                RunShortId = "01K2ABCD",
            };
            var withoutShortId = Message("run-2", InboundKind.Answer, "plain answer");

            await store.EnqueueAsync(withShortId, CancellationToken.None).ConfigureAwait(false);
            await store.EnqueueAsync(withoutShortId, CancellationToken.None).ConfigureAwait(false);

            var result = await store.PollAsync(null, NoWait, CancellationToken.None).ConfigureAwait(false);

            Assert.AreEqual(2, result.Messages.Count, "Both enqueued messages should be returned.");
            Assert.AreEqual("01K2ABCD", result.Messages[0].RunShortId,
                "An explicit RunShortId must persist and round-trip through the SQLite store.");
            Assert.IsNull(result.Messages[1].RunShortId,
                "A message persisted without a short id must poll back as null.");
        }

        [TestMethod]
        public async Task EnqueueThenPoll_RoundTripsChannelId()
        {
            var store = NewStore();
            var withChannel = new InboundMessage
            {
                RunId = "run-1",
                Kind = InboundKind.Goal,
                Text = "project A goal",
                ChannelId = "project-a",
            };
            var withoutChannel = Message("run-2", InboundKind.Goal, "legacy single-channel");

            await store.EnqueueAsync(withChannel, CancellationToken.None).ConfigureAwait(false);
            await store.EnqueueAsync(withoutChannel, CancellationToken.None).ConfigureAwait(false);

            var result = await store.PollAsync(null, NoWait, CancellationToken.None).ConfigureAwait(false);

            Assert.AreEqual(2, result.Messages.Count, "Both enqueued messages should be returned.");
            Assert.AreEqual("project-a", result.Messages[0].ChannelId,
                "An explicit ChannelId must persist and round-trip through the SQLite store.");
            Assert.IsNull(result.Messages[1].ChannelId,
                "A message persisted without a channel must poll back as null (read as the default channel downstream).");
        }

        [TestMethod]
        [Timeout(15000)]
        public async Task ParkedPoll_WakesWhenMessageEnqueued()
        {
            var store = NewStore();
            using var guard = new CancellationTokenSource(TimeSpan.FromSeconds(10));

            // Park on an empty inbox with a real wait, then enqueue: the arrival signal must wake the
            // parked poll rather than letting it sit to the deadline. guard fails fast if the signal
            // path is broken (the FixedTimeProvider delay never fires on its own).
            var pollTask = store.PollAsync("0", TimeSpan.FromSeconds(5), guard.Token);
            await store.EnqueueAsync(Message("r", InboundKind.Goal, "late arrival"), CancellationToken.None)
                .ConfigureAwait(false);

            var result = await pollTask.ConfigureAwait(false);

            Assert.AreEqual(1, result.Messages.Count, "A message enqueued during the wait should wake the parked poll.");
            Assert.AreEqual("late arrival", result.Messages[0].Text, "The awaited message should be delivered.");
        }

        [TestMethod]
        public async Task ChannelScopedPoll_ReturnsOnlyThatChannel_AndIsolatesEviction()
        {
            var store = NewStore();
            await store.EnqueueAsync(GoalOn("project-a", "a1"), CancellationToken.None).ConfigureAwait(false); // seq1
            await store.EnqueueAsync(GoalOn("project-b", "b1"), CancellationToken.None).ConfigureAwait(false); // seq2
            await store.EnqueueAsync(GoalOn("project-a", "a2"), CancellationToken.None).ConfigureAwait(false); // seq3

            var aRead = await store.PollAsync(null, "project-a", NoWait, CancellationToken.None).ConfigureAwait(false);
            CollectionAssert.AreEqual(new[] { "a1", "a2" }, aRead.Messages.Select(m => m.Text).ToList(),
                "A channel-scoped poll returns only that channel's messages, in order.");

            // Ack A through seq3. Eviction must be channel-scoped so B's seq2 (<= cursor) survives.
            await store.PollAsync(aRead.NextCursor, "project-a", NoWait, CancellationToken.None).ConfigureAwait(false);

            var bRead = await store.PollAsync(null, "project-b", NoWait, CancellationToken.None).ConfigureAwait(false);
            CollectionAssert.AreEqual(new[] { "b1" }, bRead.Messages.Select(m => m.Text).ToList(),
                "Channel B's unread message must survive channel A's ack past its global sequence.");
        }

        [TestMethod]
        public async Task NullChannelPoll_ReturnsAllChannels()
        {
            var store = NewStore();
            await store.EnqueueAsync(GoalOn("project-a", "a1"), CancellationToken.None).ConfigureAwait(false);
            await store.EnqueueAsync(GoalOn("project-b", "b1"), CancellationToken.None).ConfigureAwait(false);

            var result = await store.PollAsync(null, channelId: null, NoWait, CancellationToken.None).ConfigureAwait(false);

            Assert.AreEqual(2, result.Messages.Count, "A null channelId polls all channels (option A).");
        }

        private static InboundMessage GoalOn(string channelId, string text) => new()
        {
            RunId = "run-" + text,
            Kind = InboundKind.Goal,
            Text = text,
            ChannelId = channelId,
        };

        // Minimal IDbContextFactory the singleton store needs. Each call builds a fresh context over
        // the shared per-test db file, mirroring how AddDbContextFactory hands out short-lived contexts.
        private sealed class TestContextFactory(string connectionString) : IDbContextFactory<InboxContext>
        {
            public InboxContext CreateDbContext()
            {
                var options = new DbContextOptionsBuilder<InboxContext>()
                    .UseSqlite(connectionString)
                    .Options;
                return new InboxContext(options);
            }
        }
    }
}
