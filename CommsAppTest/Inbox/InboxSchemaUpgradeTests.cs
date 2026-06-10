using Comms.App.Abstractions;
using Comms.App.Data.Inbox;
using Comms.Models;
using Comms.Tests.Store;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Comms.Tests.Inbox
{
    [TestClass]
    public class InboxSchemaUpgradeTests
    {
        private const string OldSchemaInboxMessages =
            """
            CREATE TABLE "InboxMessages" (
                "Sequence" INTEGER NOT NULL CONSTRAINT "PK_InboxMessages" PRIMARY KEY,
                "Id" TEXT NOT NULL,
                "RunId" TEXT NULL,
                "Kind" TEXT NOT NULL,
                "Text" TEXT NULL,
                "ReceivedAtUtc" TEXT NOT NULL
            )
            """;

        private const string OldSchemaInboxSequence =
            """
            CREATE TABLE "InboxSequence" (
                "Id" INTEGER NOT NULL CONSTRAINT "PK_InboxSequence" PRIMARY KEY,
                "LastSequence" INTEGER NOT NULL
            )
            """;

        private FixedTimeProvider _time;
        private string _dbPath;
        private string _connectionString;

        [TestInitialize]
        public void Initialize()
        {
            _time = new FixedTimeProvider(new DateTimeOffset(2026, 5, 28, 12, 0, 0, TimeSpan.Zero));
            _dbPath = Path.Combine(Path.GetTempPath(), $"comms-inbox-oldschema-{Guid.NewGuid():N}.db");
            _connectionString = $"Data Source={_dbPath}";

            // Build a DB whose InboxMessages table predates the MessageThreadId column, mirroring a
            // durable file created before AB#453. EnsureCreated would leave this table untouched.
            using var conn = new SqliteConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = $"{OldSchemaInboxMessages}; {OldSchemaInboxSequence};";
            cmd.ExecuteNonQuery();
        }

        [TestCleanup]
        public void Cleanup()
        {
            SqliteConnection.ClearAllPools();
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

        [TestMethod]
        public async Task BackfillThenEnqueue_RoundTripsMessageThreadId_OnPreExistingDb()
        {
            using (var context = NewContext())
            {
                InboxSchemaUpgrade.EnsureMessageThreadIdColumn(context.Database);
            }

            var store = new SqliteInboxStore(new TestContextFactory(_connectionString), _time);
            var msg = new InboundMessage
            {
                RunId = "run-1",
                Kind = InboundKind.Answer,
                Text = "yes",
                MessageThreadId = 4242,
            };

            await store.EnqueueAsync(msg, CancellationToken.None).ConfigureAwait(false);

            var result = await store.PollAsync(null, TimeSpan.Zero, CancellationToken.None).ConfigureAwait(false);

            Assert.AreEqual(1, result.Messages.Count, "The enqueued message should round-trip on the upgraded schema.");
            Assert.AreEqual(4242, result.Messages[0].MessageThreadId,
                "MessageThreadId must persist through a DB whose table was created before the column existed.");
        }

        [TestMethod]
        public void EnsureMessageThreadIdColumn_IsIdempotent()
        {
            using var context = NewContext();

            InboxSchemaUpgrade.EnsureMessageThreadIdColumn(context.Database);
            InboxSchemaUpgrade.EnsureMessageThreadIdColumn(context.Database);

            var columnCount = context.Database
                .SqlQueryRaw<int>("SELECT COUNT(*) AS Value FROM pragma_table_info('InboxMessages') WHERE name = 'MessageThreadId'")
                .AsEnumerable()
                .First();

            Assert.AreEqual(1, columnCount,
                "A second backfill call must be a no-op: exactly one MessageThreadId column should exist.");
        }

        [TestMethod]
        public void EnsureMessageThreadIdColumn_NoTable_IsNoOp()
        {
            using var conn = new SqliteConnection(_connectionString);
            conn.Open();
            using (var drop = conn.CreateCommand())
            {
                drop.CommandText = "DROP TABLE InboxMessages; DROP TABLE InboxSequence;";
                drop.ExecuteNonQuery();
            }

            using var context = NewContext();

            InboxSchemaUpgrade.EnsureMessageThreadIdColumn(context.Database);

            var tableCount = context.Database
                .SqlQueryRaw<int>("SELECT COUNT(*) AS Value FROM sqlite_master WHERE type = 'table' AND name = 'InboxMessages'")
                .AsEnumerable()
                .First();

            Assert.AreEqual(0, tableCount,
                "With no InboxMessages table the backfill must do nothing, not create or alter a table.");
        }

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
