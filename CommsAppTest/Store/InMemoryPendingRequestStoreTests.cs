using Comms.App.Abstractions;
using Comms.App.Data.Requests;
using Comms.Models;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Comms.Tests.Store
{
    [TestClass]
    public class InMemoryPendingRequestStoreTests
    {
        private FixedTimeProvider _time;
        private IPendingRequestStore _store;

        [TestInitialize]
        public void Initialize()
        {
            _time = new FixedTimeProvider(new DateTimeOffset(2026, 5, 28, 12, 0, 0, TimeSpan.Zero));
            _store = new InMemoryPendingRequestStore(PendingRequestStoreTestData.Settings(), _time);
        }

        [TestMethod]
        public async Task SaveThenFind_RoundTripsPendingRequest()
        {
            var request = PendingRequestStoreTestData.Request(question: "Ship release 1.4?");
            await _store.SaveAsync(request, "token-abc", CancellationToken.None).ConfigureAwait(false);

            var found = await _store.FindAsync(request.RequestId, CancellationToken.None).ConfigureAwait(false);

            Assert.IsNotNull(found, "Saved request should be retrievable.");
            Assert.AreEqual(request.RequestId, found.RequestId, "RequestId should round-trip.");
            Assert.AreEqual("Ship release 1.4?", found.Question, "Question payload should round-trip.");
            Assert.AreEqual("telegram", found.ChannelId, "ChannelId should round-trip.");
            Assert.AreEqual(2, found.Choices.Count, "Choices should round-trip.");
            Assert.AreEqual(YesNo.Confirm.Id, found.Choices[0].Id, "First choice id should round-trip.");
            Assert.AreEqual(Severity.Warning, found.Severity, "Severity should round-trip.");
        }

        [TestMethod]
        public async Task TryComplete_TwoConcurrentAnswers_ExactlyOneApplied_FirstWins()
        {
            var request = PendingRequestStoreTestData.Request();
            await _store.SaveAsync(request, "token", CancellationToken.None).ConfigureAwait(false);

            var confirm = PendingRequestStoreTestData.ConfirmAnswer(request.RequestId, _time.GetUtcNow());
            var deny = PendingRequestStoreTestData.DenyAnswer(request.RequestId, _time.GetUtcNow());

            var first = _store.TryCompleteAsync(request.RequestId, confirm, CancellationToken.None);
            var second = _store.TryCompleteAsync(request.RequestId, deny, CancellationToken.None);
            var results = await Task.WhenAll(first, second).ConfigureAwait(false);

            int appliedCount = results.Count(applied => applied);
            Assert.AreEqual(1, appliedCount,
                $"Exactly one concurrent answer should apply; got {appliedCount}.");
        }

        [TestMethod]
        public async Task TryComplete_DuplicateLateAttempt_IsNoOp_RowUnchanged()
        {
            var request = PendingRequestStoreTestData.Request();
            await _store.SaveAsync(request, "token", CancellationToken.None).ConfigureAwait(false);

            var confirm = PendingRequestStoreTestData.ConfirmAnswer(request.RequestId, _time.GetUtcNow());
            var firstApplied = await _store.TryCompleteAsync(request.RequestId, confirm, CancellationToken.None)
                .ConfigureAwait(false);

            var lateDeny = PendingRequestStoreTestData.DenyAnswer(request.RequestId, _time.GetUtcNow());
            var lateApplied = await _store.TryCompleteAsync(request.RequestId, lateDeny, CancellationToken.None)
                .ConfigureAwait(false);

            Assert.IsTrue(firstApplied, "First completion should apply.");
            Assert.IsFalse(lateApplied, "Late duplicate completion should be a no-op (not applied).");

            var pending = await _store.GetPendingAsync(CancellationToken.None).ConfigureAwait(false);
            Assert.AreEqual(0, pending.Count, "Resolved row should no longer be pending.");
        }

        [TestMethod]
        public async Task GetPending_ReturnsOnlyPendingRows()
        {
            var pendingRequest = PendingRequestStoreTestData.Request(question: "still open");
            var answeredRequest = PendingRequestStoreTestData.Request(question: "already answered");
            await _store.SaveAsync(pendingRequest, "t1", CancellationToken.None).ConfigureAwait(false);
            await _store.SaveAsync(answeredRequest, "t2", CancellationToken.None).ConfigureAwait(false);

            var answer = PendingRequestStoreTestData.ConfirmAnswer(answeredRequest.RequestId, _time.GetUtcNow());
            await _store.TryCompleteAsync(answeredRequest.RequestId, answer, CancellationToken.None)
                .ConfigureAwait(false);

            var pending = await _store.GetPendingAsync(CancellationToken.None).ConfigureAwait(false);

            Assert.AreEqual(1, pending.Count, "Only the unanswered request should be pending.");
            Assert.AreEqual(pendingRequest.RequestId, pending[0].RequestId,
                "The pending row should be the unanswered request.");
            Assert.AreEqual("still open", pending[0].Question, "Pending payload should round-trip.");
        }

        [TestMethod]
        public async Task TryComplete_TimedOut_TransitionsPendingToTimedOut()
        {
            var request = PendingRequestStoreTestData.Request();
            await _store.SaveAsync(request, "token", CancellationToken.None).ConfigureAwait(false);

            var timeout = PendingRequestStoreTestData.TimedOutAnswer(request.RequestId, _time.GetUtcNow());
            var applied = await _store.TryCompleteAsync(request.RequestId, timeout, CancellationToken.None)
                .ConfigureAwait(false);

            Assert.IsTrue(applied, "Pending -> TimedOut transition should apply.");
            var pending = await _store.GetPendingAsync(CancellationToken.None).ConfigureAwait(false);
            Assert.AreEqual(0, pending.Count, "Timed-out row should no longer be pending.");
        }
    }
}
