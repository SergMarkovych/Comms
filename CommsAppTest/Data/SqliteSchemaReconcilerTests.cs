using Comms.App.Data;
using Comms.App.Data.Inbox;
using Comms.App.Data.Requests;
using Comms.Models;
using Comms.Tests.Store;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Comms.Tests.Data
{
    [TestClass]
    public class SqliteSchemaReconcilerTests
    {
        // The exact EF-generated DDL for InboxMessages as it stood BEFORE MessageThreadId was added
        // (AB#453). Verified against context.Database.GenerateCreateScript() on the current model with
        // the MessageThreadId line removed. A DB created at this revision is what the reconciler must heal.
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

        private const string InboxSequenceSchema =
            """
            CREATE TABLE "InboxSequence" (
                "Id" INTEGER NOT NULL CONSTRAINT "PK_InboxSequence" PRIMARY KEY,
                "LastSequence" INTEGER NOT NULL
            )
            """;

        // PendingRequests with the AnswerOutcome (nullable TEXT) column deliberately removed, to prove
        // the reconciler heals an arbitrary later-added nullable column on the second durable store.
        private const string PendingSchemaWithoutAnswerOutcome =
            """
            CREATE TABLE "PendingRequests" (
                "RequestId" TEXT NOT NULL CONSTRAINT "PK_PendingRequests" PRIMARY KEY,
                "CorrelationToken" TEXT NULL,
                "ChannelId" TEXT NULL,
                "Payload" TEXT NULL,
                "Status" TEXT NOT NULL,
                "Deadline" TEXT NOT NULL,
                "DefaultOnTimeout" TEXT NULL,
                "CreatedAtUtc" TEXT NOT NULL,
                "SelectedOptionId" TEXT NULL,
                "SelectedOptionLabel" TEXT NULL,
                "AnsweredAtUtc" TEXT NULL
            )
            """;

        // InboxMessages missing the NON-nullable ReceivedAtUtc column, to prove the reconciler refuses
        // to add a NOT NULL column and logs an error instead of crashing.
        private const string InboxMissingNonNullable =
            """
            CREATE TABLE "InboxMessages" (
                "Sequence" INTEGER NOT NULL CONSTRAINT "PK_InboxMessages" PRIMARY KEY,
                "Id" TEXT NOT NULL,
                "RunId" TEXT NULL,
                "Kind" TEXT NOT NULL,
                "Text" TEXT NULL,
                "MessageThreadId" INTEGER NULL
            )
            """;

        private FixedTimeProvider _time;
        private string _dbPath;
        private string _connectionString;

        [TestInitialize]
        public void Initialize()
        {
            _time = new FixedTimeProvider(new DateTimeOffset(2026, 5, 28, 12, 0, 0, TimeSpan.Zero));
            _dbPath = Path.Combine(Path.GetTempPath(), $"comms-reconcile-{Guid.NewGuid():N}.db");
            _connectionString = $"Data Source={_dbPath}";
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

        private void Seed(params string[] ddlStatements)
        {
            using var conn = new SqliteConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = string.Join("; ", ddlStatements) + ";";
            cmd.ExecuteNonQuery();
        }

        private InboxContext NewInboxContext()
        {
            var options = new DbContextOptionsBuilder<InboxContext>()
                .UseSqlite(_connectionString)
                .Options;
            return new InboxContext(options);
        }

        private PendingRequestContext NewPendingContext()
        {
            var options = new DbContextOptionsBuilder<PendingRequestContext>()
                .UseSqlite(_connectionString)
                .Options;
            return new PendingRequestContext(options);
        }

        private static List<string> Columns(SqliteConnection conn, string table)
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = $"SELECT name FROM pragma_table_info('{table}')";
            using var reader = cmd.ExecuteReader();
            var names = new List<string>();
            while (reader.Read())
            {
                names.Add(reader.GetString(0));
            }

            return names;
        }

        [TestMethod]
        public async Task PreExistingInboxDb_AfterReconcile_RoundTripsMessageThreadId()
        {
            Seed(OldSchemaInboxMessages, InboxSequenceSchema);

            using (var context = NewInboxContext())
            {
                SqliteSchemaReconciler.EnsureModelColumns(
                    context, typeof(InboxRow), NullLogger.Instance);
            }

            var store = new SqliteInboxStore(new TestInboxContextFactory(_connectionString), _time);
            var msg = new InboundMessage
            {
                RunId = "run-1",
                Kind = InboundKind.Answer,
                Text = "yes",
                MessageThreadId = 4242,
            };

            await store.EnqueueAsync(msg, CancellationToken.None).ConfigureAwait(false);
            var result = await store.PollAsync(null, TimeSpan.Zero, CancellationToken.None).ConfigureAwait(false);

            Assert.AreEqual(1, result.Messages.Count,
                "The enqueued message should round-trip on the reconciled schema.");
            Assert.AreEqual(4242, result.Messages[0].MessageThreadId,
                "MessageThreadId must persist through a DB whose table predated the column.");
        }

        [TestMethod]
        public async Task PreExistingInboxDb_AfterReconcile_RoundTripsChannelId()
        {
            // Guards the exact production heal path for the per-channel column: an existing inbox DB
            // that predates ChannelId must have it ALTER-added by the reconciler so a per-channel
            // enqueue round-trips. The fresh-DB round-trip test exercises the convention path, not this.
            Seed(OldSchemaInboxMessages, InboxSequenceSchema);

            using (var context = NewInboxContext())
            {
                SqliteSchemaReconciler.EnsureModelColumns(
                    context, typeof(InboxRow), NullLogger.Instance);
            }

            using (var conn = new SqliteConnection(_connectionString))
            {
                conn.Open();
                CollectionAssert.Contains(Columns(conn, "InboxMessages"), "ChannelId",
                    "The reconciler must ALTER-add the ChannelId column to a pre-existing inbox table.");
            }

            var store = new SqliteInboxStore(new TestInboxContextFactory(_connectionString), _time);
            var msg = new InboundMessage
            {
                RunId = "run-1",
                Kind = InboundKind.Goal,
                Text = "project A goal",
                ChannelId = "project-a",
            };

            await store.EnqueueAsync(msg, CancellationToken.None).ConfigureAwait(false);
            var result = await store.PollAsync(null, TimeSpan.Zero, CancellationToken.None).ConfigureAwait(false);

            Assert.AreEqual(1, result.Messages.Count,
                "The enqueued message should round-trip on the reconciled schema.");
            Assert.AreEqual("project-a", result.Messages[0].ChannelId,
                "ChannelId must persist through a DB whose table predated the column.");
        }

        [TestMethod]
        public async Task PreExistingInboxDb_WithoutReconcile_FailsOnMissingColumn()
        {
            // Proves the regression the reconciler exists to fix: an enqueue against the old schema
            // (missing the later-added nullable columns) throws "no column named ...". This is the
            // failure PreExistingInboxDb_AfterReconcile_RoundTripsMessageThreadId would hit without the heal.
            Seed(OldSchemaInboxMessages, InboxSequenceSchema);

            var store = new SqliteInboxStore(new TestInboxContextFactory(_connectionString), _time);
            var msg = new InboundMessage
            {
                RunId = "run-1",
                Kind = InboundKind.Answer,
                Text = "yes",
                MessageThreadId = 4242,
            };

            var ex = await Assert.ThrowsExactlyAsync<DbUpdateException>(
                async () => await store.EnqueueAsync(msg, CancellationToken.None).ConfigureAwait(false))
                .ConfigureAwait(false);

            var sqlite = ex.InnerException as SqliteException;
            Assert.IsNotNull(sqlite, "EF should wrap the underlying SqliteException.");
            StringAssert.Contains(sqlite.Message, "no column named",
                "Without the reconciler, persisting a model column absent from the pre-existing table must fail.");
        }

        [TestMethod]
        public void AddsArbitraryMissingNullableColumn_OnInbox()
        {
            // The old inbox schema is missing nullable model columns (MessageThreadId, ChannelId);
            // the reconciler should add them from the model with zero column-specific code.
            Seed(OldSchemaInboxMessages, InboxSequenceSchema);

            using (var context = NewInboxContext())
            {
                SqliteSchemaReconciler.EnsureModelColumns(
                    context, typeof(InboxRow), NullLogger.Instance);
            }

            using var conn = new SqliteConnection(_connectionString);
            conn.Open();
            CollectionAssert.Contains(Columns(conn, "InboxMessages"), "MessageThreadId",
                "The reconciler should have added the missing nullable model column.");
        }

        // AB#840: an inbox DB created before RunShortId existed gains the column on startup, so a
        // short-id /answer can be persisted without a manual migration.
        [TestMethod]
        public void AddsRunShortIdColumn_OnPreExistingInbox()
        {
            Seed(OldSchemaInboxMessages, InboxSequenceSchema);

            using (var context = NewInboxContext())
            {
                SqliteSchemaReconciler.EnsureModelColumns(
                    context, typeof(InboxRow), NullLogger.Instance);
            }

            using var conn = new SqliteConnection(_connectionString);
            conn.Open();
            CollectionAssert.Contains(Columns(conn, "InboxMessages"), "RunShortId",
                "The reconciler should have added the nullable RunShortId column.");
        }

        [TestMethod]
        public void AddsArbitraryMissingNullableColumn_OnPendingRequests()
        {
            // Second durable store: a nullable column (AnswerOutcome) absent from a pre-existing table
            // is healed generically, proving the reconciler is not inbox-specific.
            Seed(PendingSchemaWithoutAnswerOutcome);

            using (var context = NewPendingContext())
            {
                SqliteSchemaReconciler.EnsureModelColumns(
                    context, typeof(PendingRequestRow), NullLogger.Instance);
            }

            using var conn = new SqliteConnection(_connectionString);
            conn.Open();
            CollectionAssert.Contains(Columns(conn, "PendingRequests"), "AnswerOutcome",
                "The reconciler should have added the missing nullable column on the pending store too.");
        }

        [TestMethod]
        public void Idempotent_RunningTwice_YieldsExactlyOneOfEachColumn()
        {
            Seed(OldSchemaInboxMessages, InboxSequenceSchema);

            using (var context = NewInboxContext())
            {
                SqliteSchemaReconciler.EnsureModelColumns(context, typeof(InboxRow), NullLogger.Instance);
                SqliteSchemaReconciler.EnsureModelColumns(context, typeof(InboxRow), NullLogger.Instance);
            }

            using var conn = new SqliteConnection(_connectionString);
            conn.Open();
            var threadIdCount = Columns(conn, "InboxMessages").Count(c => c == "MessageThreadId");

            Assert.AreEqual(1, threadIdCount,
                "A second reconcile pass must be a no-op: exactly one MessageThreadId column should exist.");
        }

        [TestMethod]
        public void NoTable_IsNoOp_DoesNotThrowOrCreateTable()
        {
            // No tables seeded at all. EnsureCreated would build them whole on a real startup; the
            // reconciler must not create or alter anything when the table is absent.
            using (var context = NewInboxContext())
            {
                SqliteSchemaReconciler.EnsureModelColumns(context, typeof(InboxRow), NullLogger.Instance);
            }

            using var conn = new SqliteConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText =
                "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'InboxMessages'";
            var tableCount = Convert.ToInt64(cmd.ExecuteScalar());

            Assert.AreEqual(0L, tableCount,
                "With no InboxMessages table the reconciler must neither throw nor create a table.");
        }

        [TestMethod]
        public void NonNullableMissingColumn_NotAdded_LogsError_DoesNotThrow()
        {
            // ReceivedAtUtc is a NON-nullable model column. SQLite cannot ALTER ADD a NOT NULL column to
            // a populated table, and a silent default would corrupt timestamps. The reconciler must skip
            // it, log an error naming table+column, and not throw.
            Seed(InboxMissingNonNullable, InboxSequenceSchema);

            var logger = new CapturingLogger();

            using (var context = NewInboxContext())
            {
                SqliteSchemaReconciler.EnsureModelColumns(context, typeof(InboxRow), logger);
            }

            using var conn = new SqliteConnection(_connectionString);
            conn.Open();
            CollectionAssert.DoesNotContain(Columns(conn, "InboxMessages"), "ReceivedAtUtc",
                "A NON-nullable column must NOT be auto-added.");

            var errors = logger.Entries.Where(e => e.Level == LogLevel.Error).ToList();
            Assert.AreEqual(1, errors.Count, "Exactly one error should be logged for the non-nullable gap.");
            StringAssert.Contains(errors[0].Message, "ReceivedAtUtc",
                "The error must name the missing non-nullable column.");
            StringAssert.Contains(errors[0].Message, "InboxMessages",
                "The error must name the affected table.");
        }

        private sealed class TestInboxContextFactory(string connectionString) : IDbContextFactory<InboxContext>
        {
            public InboxContext CreateDbContext()
            {
                var options = new DbContextOptionsBuilder<InboxContext>()
                    .UseSqlite(connectionString)
                    .Options;
                return new InboxContext(options);
            }
        }

        private sealed class CapturingLogger : ILogger
        {
            public List<(LogLevel Level, string Message)> Entries { get; } = [];

            public IDisposable BeginScope<TState>(TState state) where TState : notnull => NullScope.Instance;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(
                LogLevel logLevel,
                EventId eventId,
                TState state,
                Exception exception,
                Func<TState, Exception, string> formatter)
            {
                Entries.Add((logLevel, formatter(state, exception)));
            }

            private sealed class NullScope : IDisposable
            {
                public static readonly NullScope Instance = new();

                public void Dispose()
                {
                }
            }
        }
    }
}
