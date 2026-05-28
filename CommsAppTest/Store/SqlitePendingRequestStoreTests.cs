using Comms.App.Abstractions;
using Comms.App.Data.Requests;
using Comms.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Comms.Tests.Store
{
    [TestClass]
    public class SqlitePendingRequestStoreTests
    {
        private FixedTimeProvider _time;
        private string _dbPath;
        private string _connectionString;

        [TestInitialize]
        public void Initialize()
        {
            _time = new FixedTimeProvider(new DateTimeOffset(2026, 5, 28, 12, 0, 0, TimeSpan.Zero));
            _dbPath = Path.Combine(Path.GetTempPath(), $"comms-pending-{Guid.NewGuid():N}.db");
            _connectionString = $"Data Source={_dbPath}";

            using var context = NewContext();
            context.Database.EnsureCreated();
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

        private PendingRequestContext NewContext()
        {
            var options = new DbContextOptionsBuilder<PendingRequestContext>()
                .UseSqlite(_connectionString)
                .Options;
            return new PendingRequestContext(options);
        }

        private IPendingRequestStore NewStore(PendingRequestContext context)
        {
            return new SqlitePendingRequestStore(context, PendingRequestStoreTestData.Settings(), _time);
        }

        [TestMethod]
        public async Task SaveThenFind_RoundTripsPendingRequest()
        {
            var request = PendingRequestStoreTestData.Request(question: "Ship release 1.4?");

            using (var ctx = NewContext())
            {
                await NewStore(ctx).SaveAsync(request, "token-abc", CancellationToken.None).ConfigureAwait(false);
            }

            using (var ctx = NewContext())
            {
                var found = await NewStore(ctx).FindAsync(request.RequestId, CancellationToken.None)
                    .ConfigureAwait(false);

                Assert.IsNotNull(found, "Saved request should be retrievable.");
                Assert.AreEqual(request.RequestId, found.RequestId, "RequestId should round-trip.");
                Assert.AreEqual("Ship release 1.4?", found.Question, "Question payload should round-trip.");
                Assert.AreEqual("telegram", found.ChannelId, "ChannelId should round-trip.");
                Assert.AreEqual(Severity.Warning, found.Severity, "Severity should round-trip.");
            }
        }

        [TestMethod]
        public async Task PersistsAcrossSeparateContextInstances()
        {
            var request = PendingRequestStoreTestData.Request(question: "durable?");

            using (var saveCtx = NewContext())
            {
                await NewStore(saveCtx).SaveAsync(request, "token", CancellationToken.None).ConfigureAwait(false);
            }

            // A brand-new context + connection proves the row survives outside the writer instance.
            using (var readCtx = NewContext())
            {
                var pending = await NewStore(readCtx).GetPendingAsync(CancellationToken.None).ConfigureAwait(false);

                Assert.AreEqual(1, pending.Count, "Saved row should survive into a new context instance.");
                Assert.AreEqual(request.RequestId, pending[0].RequestId, "Durable row id should match.");
                Assert.AreEqual("durable?", pending[0].Question, "Durable payload should match.");
            }
        }

        [TestMethod]
        public async Task TryComplete_TwoConcurrentAnswers_ExactlyOneApplied()
        {
            var request = PendingRequestStoreTestData.Request();
            using (var ctx = NewContext())
            {
                await NewStore(ctx).SaveAsync(request, "token", CancellationToken.None).ConfigureAwait(false);
            }

            var confirm = PendingRequestStoreTestData.ConfirmAnswer(request.RequestId, _time.GetUtcNow());
            var deny = PendingRequestStoreTestData.DenyAnswer(request.RequestId, _time.GetUtcNow());

            // Each concurrent attempt uses its own context/connection, as in production scope-per-request.
            using var ctx1 = NewContext();
            using var ctx2 = NewContext();
            var first = NewStore(ctx1).TryCompleteAsync(request.RequestId, confirm, CancellationToken.None);
            var second = NewStore(ctx2).TryCompleteAsync(request.RequestId, deny, CancellationToken.None);
            var results = await Task.WhenAll(first, second).ConfigureAwait(false);

            int appliedCount = results.Count(applied => applied);
            Assert.AreEqual(1, appliedCount,
                $"Exactly one concurrent answer should apply; got {appliedCount}.");
        }

        [TestMethod]
        public async Task TryComplete_LateDuplicate_IsNoOp_FirstAnswerStands()
        {
            var request = PendingRequestStoreTestData.Request();
            using (var ctx = NewContext())
            {
                await NewStore(ctx).SaveAsync(request, "token", CancellationToken.None).ConfigureAwait(false);
            }

            bool firstApplied;
            using (var ctx = NewContext())
            {
                var confirm = PendingRequestStoreTestData.ConfirmAnswer(request.RequestId, _time.GetUtcNow());
                firstApplied = await NewStore(ctx).TryCompleteAsync(request.RequestId, confirm, CancellationToken.None)
                    .ConfigureAwait(false);
            }

            bool lateApplied;
            using (var ctx = NewContext())
            {
                var deny = PendingRequestStoreTestData.DenyAnswer(request.RequestId, _time.GetUtcNow());
                lateApplied = await NewStore(ctx).TryCompleteAsync(request.RequestId, deny, CancellationToken.None)
                    .ConfigureAwait(false);
            }

            Assert.IsTrue(firstApplied, "First completion should apply.");
            Assert.IsFalse(lateApplied, "Late duplicate completion should be a no-op (not applied).");

            using (var ctx = NewContext())
            {
                var row = await ctx.PendingRequests.AsNoTracking()
                    .FirstAsync(r => r.RequestId == request.RequestId).ConfigureAwait(false);

                Assert.AreEqual(PendingRequestStatus.Answered, row.Status, "Row should be Answered.");
                Assert.AreEqual(YesNo.Confirm.Id, row.SelectedOptionId,
                    "First answer (Confirm) should stand; late Deny must not overwrite it.");
            }
        }

        [TestMethod]
        public async Task GetPending_ReturnsOnlyPendingRows()
        {
            var pendingRequest = PendingRequestStoreTestData.Request(question: "still open");
            var answeredRequest = PendingRequestStoreTestData.Request(question: "already answered");

            using (var ctx = NewContext())
            {
                var store = NewStore(ctx);
                await store.SaveAsync(pendingRequest, "t1", CancellationToken.None).ConfigureAwait(false);
                await store.SaveAsync(answeredRequest, "t2", CancellationToken.None).ConfigureAwait(false);
            }

            using (var ctx = NewContext())
            {
                var answer = PendingRequestStoreTestData.ConfirmAnswer(answeredRequest.RequestId, _time.GetUtcNow());
                await NewStore(ctx).TryCompleteAsync(answeredRequest.RequestId, answer, CancellationToken.None)
                    .ConfigureAwait(false);
            }

            using (var ctx = NewContext())
            {
                var pending = await NewStore(ctx).GetPendingAsync(CancellationToken.None).ConfigureAwait(false);

                Assert.AreEqual(1, pending.Count, "Only the unanswered request should be pending.");
                Assert.AreEqual(pendingRequest.RequestId, pending[0].RequestId,
                    "The pending row should be the unanswered request.");
                Assert.AreEqual("still open", pending[0].Question, "Pending payload should round-trip.");
            }
        }
    }
}
