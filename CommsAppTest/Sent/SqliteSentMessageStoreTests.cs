using Comms.App.Abstractions;
using Comms.App.Data.Sent;
using Comms.Models;
using Comms.Tests.Store;
using Microsoft.EntityFrameworkCore;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Comms.Tests.Sent
{
    [TestClass]
    public class SqliteSentMessageStoreTests
    {
        private FixedTimeProvider _time;
        private string _dbPath;
        private string _connectionString;

        [TestInitialize]
        public void Initialize()
        {
            _time = new FixedTimeProvider(new DateTimeOffset(2026, 6, 30, 12, 0, 0, TimeSpan.Zero));
            _dbPath = Path.Combine(Path.GetTempPath(), $"comms-sent-{Guid.NewGuid():N}.db");
            _connectionString = $"Data Source={_dbPath}";

            using var context = NewContext();
            context.Database.EnsureCreated();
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

        private SentMessageContext NewContext()
        {
            var options = new DbContextOptionsBuilder<SentMessageContext>()
                .UseSqlite(_connectionString)
                .Options;
            return new SentMessageContext(options);
        }

        private ISentMessageStore NewStore() =>
            new SqliteSentMessageStore(new TestContextFactory(_connectionString), _time);

        private static SentMessage Message(long messageId, long chatId, string channelId, string text) =>
            new()
            {
                MessageId = messageId,
                ChatId = chatId,
                ChannelId = channelId,
                Text = text,
            };

        [TestMethod]
        public async Task RecordThenRead_RoundTripsFields()
        {
            var store = NewStore();
            await store.RecordAsync(Message(42, 123456789, "cha", "delivered"), CancellationToken.None)
                .ConfigureAwait(false);

            var rows = await store.ReadAsync(channelId: null, CancellationToken.None).ConfigureAwait(false);

            Assert.AreEqual(1, rows.Count, "The recorded message should be read back.");
            var row = rows[0];
            Assert.AreEqual(42, row.MessageId, "MessageId should round-trip.");
            Assert.AreEqual(123456789, row.ChatId, "ChatId should round-trip.");
            Assert.AreEqual("cha", row.ChannelId, "ChannelId should round-trip.");
            Assert.AreEqual("delivered", row.Text, "Text should round-trip.");
            Assert.AreEqual(_time.GetUtcNow(), row.SentAt, "SentAt should be stamped from the time provider.");
        }

        [TestMethod]
        public async Task Read_WithChannelId_ReturnsOnlyMatchingChannel()
        {
            var store = NewStore();
            await store.RecordAsync(Message(1, 100, "cha", "for cha"), CancellationToken.None).ConfigureAwait(false);
            await store.RecordAsync(Message(2, 200, "chb", "for chb"), CancellationToken.None).ConfigureAwait(false);

            var rows = await store.ReadAsync("cha", CancellationToken.None).ConfigureAwait(false);

            Assert.AreEqual(1, rows.Count, "Only the matching channel's rows should be returned.");
            Assert.AreEqual("for cha", rows[0].Text, "The returned row must belong to the requested channel.");
        }

        [TestMethod]
        public async Task Read_NullChannelId_ReturnsAllChannels()
        {
            var store = NewStore();
            await store.RecordAsync(Message(1, 100, "cha", "for cha"), CancellationToken.None).ConfigureAwait(false);
            await store.RecordAsync(Message(2, 200, "chb", "for chb"), CancellationToken.None).ConfigureAwait(false);

            var rows = await store.ReadAsync(channelId: null, CancellationToken.None).ConfigureAwait(false);

            Assert.AreEqual(2, rows.Count, "An unscoped read must return every channel's rows.");
        }

        [TestMethod]
        public async Task PersistsAcrossSeparateStoreInstances()
        {
            var writer = NewStore();
            await writer.RecordAsync(Message(7, 700, "cha", "durable"), CancellationToken.None).ConfigureAwait(false);

            var reader = NewStore();
            var rows = await reader.ReadAsync("cha", CancellationToken.None).ConfigureAwait(false);

            Assert.AreEqual(1, rows.Count, "Recorded message should survive into a fresh store instance.");
            Assert.AreEqual("durable", rows[0].Text, "Durable payload should match.");
        }

        private sealed class TestContextFactory(string connectionString) : IDbContextFactory<SentMessageContext>
        {
            public SentMessageContext CreateDbContext()
            {
                var options = new DbContextOptionsBuilder<SentMessageContext>()
                    .UseSqlite(connectionString)
                    .Options;
                return new SentMessageContext(options);
            }
        }
    }
}
