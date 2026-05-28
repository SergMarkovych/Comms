using Comms.App.Abstractions;
using Comms.App.Data.Requests;
using Comms.App.Engine;
using Comms.App.Services;
using Comms.Models;
using Comms.Types.Configurations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Comms.Tests.Engine
{
    [TestClass]
    public class ApprovalEngineTests
    {
        private static readonly TimeSpan ShortWait = TimeSpan.FromMilliseconds(300);

        private IServiceProvider _provider;
        private IPendingRequestStore _store;
        private ICorrelationTokenService _tokenService;
        private ApprovalEngine _engine;

        [TestInitialize]
        public void Initialize()
        {
            var settings = Settings();

            var services = new ServiceCollection();
            services.AddSingleton(settings);
            services.AddSingleton(TimeProvider.System);
            services.AddSingleton<IPendingRequestStore, InMemoryPendingRequestStore>();
            _provider = services.BuildServiceProvider();

            _store = _provider.GetRequiredService<IPendingRequestStore>();
            _tokenService = new CorrelationTokenService(settings);
            _engine = new ApprovalEngine(
                _provider.GetRequiredService<IServiceScopeFactory>(),
                _tokenService,
                TimeProvider.System);
        }

        [TestMethod]
        public async Task CreateAwaitComplete_ResolvesWithCompletedAnswer()
        {
            var request = Request("Approve deploy?");
            var ticket = await _engine.CreatePendingAsync(request, CancellationToken.None).ConfigureAwait(false);

            var awaiting = _engine.AwaitAnswerAsync(ticket.RequestId, TimeSpan.FromSeconds(5), CancellationToken.None);
            var applied = await _engine.CompleteAsync(ticket.Token, YesNo.Confirm, CancellationToken.None)
                .ConfigureAwait(false);
            var answer = await awaiting.ConfigureAwait(false);

            Assert.IsTrue(applied, "First completion should apply.");
            Assert.IsNotNull(answer, "Awaiter should resolve with the completed answer.");
            Assert.AreEqual(ticket.RequestId, answer.RequestId, "Answer should carry the request id.");
            Assert.AreEqual(AnswerOutcome.Answered, answer.Outcome, "Outcome should be Answered.");
            Assert.AreEqual(YesNo.Confirm.Id, answer.SelectedOption.Id, "Selected option should be Confirm.");
            Assert.IsTrue(answer.IsConfirmed, "Confirm answer should report IsConfirmed.");
        }

        [TestMethod]
        public async Task CompleteBeforeAwait_ReplyBeatsWait_ReturnsAnswerImmediately()
        {
            var request = Request("Roll forward?");
            var ticket = await _engine.CreatePendingAsync(request, CancellationToken.None).ConfigureAwait(false);

            var applied = await _engine.CompleteAsync(ticket.Token, YesNo.Deny, CancellationToken.None)
                .ConfigureAwait(false);

            var answer = await _engine.AwaitAnswerAsync(ticket.RequestId, ShortWait, CancellationToken.None)
                .ConfigureAwait(false);

            Assert.IsTrue(applied, "Completion before await should apply.");
            Assert.IsNotNull(answer, "Await after completion should observe the stored answer.");
            Assert.AreEqual(AnswerOutcome.Answered, answer.Outcome, "Outcome should be Answered.");
            Assert.AreEqual(YesNo.Deny.Id, answer.SelectedOption.Id, "Stored selection should be Deny.");
        }

        [TestMethod]
        public async Task Timeout_SweeperResolvesPastDeadlineRow_WithFailClosedDefault()
        {
            var settings = Settings(defaultOnTimeout: OnTimeout.Reject, defaultTimeout: TimeSpan.Zero);
            var (store, engine, provider) = BuildPipeline(settings);
            var sweeper = new TimeoutSweeper(
                provider.GetRequiredService<IServiceScopeFactory>(),
                engine,
                settings,
                TimeProvider.System,
                NullLogger<TimeoutSweeper>.Instance);

            var request = Request("Delete production database?");
            var ticket = await engine.CreatePendingAsync(request, CancellationToken.None).ConfigureAwait(false);

            var awaiting = engine.AwaitAnswerAsync(ticket.RequestId, TimeSpan.FromSeconds(5), CancellationToken.None);
            await sweeper.SweepOnceAsync(CancellationToken.None).ConfigureAwait(false);
            var answer = await awaiting.ConfigureAwait(false);

            Assert.IsNotNull(answer, "Concurrent awaiter should observe the timeout default.");
            Assert.AreEqual(AnswerOutcome.TimedOut, answer.Outcome, "Outcome should be TimedOut.");
            Assert.AreEqual(YesNo.Deny.Id, answer.SelectedOption.Id,
                "Fail-closed default (Reject) should resolve to Deny.");
            Assert.IsFalse(answer.IsConfirmed, "A fail-closed timeout must not be confirmed.");

            var pending = await store.GetPendingRowsAsync(CancellationToken.None).ConfigureAwait(false);
            Assert.AreEqual(0, pending.Count, "Swept row should no longer be pending.");
        }

        [TestMethod]
        public async Task DuplicateComplete_SecondAttempt_ReturnsFalse_RowUnchanged()
        {
            var request = Request("Approve?");
            var ticket = await _engine.CreatePendingAsync(request, CancellationToken.None).ConfigureAwait(false);

            var first = await _engine.CompleteAsync(ticket.Token, YesNo.Confirm, CancellationToken.None)
                .ConfigureAwait(false);
            var second = await _engine.CompleteAsync(ticket.Token, YesNo.Deny, CancellationToken.None)
                .ConfigureAwait(false);

            Assert.IsTrue(first, "First completion should apply.");
            Assert.IsFalse(second, "Second (duplicate) completion should be a no-op.");

            var row = await _store.GetRowAsync(ticket.RequestId, CancellationToken.None).ConfigureAwait(false);
            Assert.AreEqual(PendingRequestStatus.Answered, row.Status, "Row stays Answered.");
            Assert.AreEqual(YesNo.Confirm.Id, row.SelectedOptionId,
                "The first writer's selection (Confirm) must be preserved.");
        }

        [TestMethod]
        public async Task Unanswered_WithinMaxWait_ReturnsNull_The204Case()
        {
            var request = Request("Still open?");
            var ticket = await _engine.CreatePendingAsync(request, CancellationToken.None).ConfigureAwait(false);

            var answer = await _engine.AwaitAnswerAsync(ticket.RequestId, ShortWait, CancellationToken.None)
                .ConfigureAwait(false);

            Assert.IsNull(answer, "An unanswered request should return null (long-poll -> 204).");
        }

        [TestMethod]
        public async Task TwoConcurrentAwaiters_OnSameId_BothObserveTheAnswer()
        {
            var request = Request("Approve concurrently?");
            var ticket = await _engine.CreatePendingAsync(request, CancellationToken.None).ConfigureAwait(false);

            var awaiterA = _engine.AwaitAnswerAsync(ticket.RequestId, TimeSpan.FromSeconds(5), CancellationToken.None);
            var awaiterB = _engine.AwaitAnswerAsync(ticket.RequestId, TimeSpan.FromSeconds(5), CancellationToken.None);

            await _engine.CompleteAsync(ticket.Token, YesNo.Confirm, CancellationToken.None).ConfigureAwait(false);

            var results = await Task.WhenAll(awaiterA, awaiterB).ConfigureAwait(false);

            Assert.IsNotNull(results[0], "First awaiter should observe the answer.");
            Assert.IsNotNull(results[1], "Second awaiter should observe the answer.");
            Assert.AreEqual(YesNo.Confirm.Id, results[0].SelectedOption.Id, "Awaiter A selection should be Confirm.");
            Assert.AreEqual(YesNo.Confirm.Id, results[1].SelectedOption.Id, "Awaiter B selection should be Confirm.");
        }

        private (IPendingRequestStore Store, ApprovalEngine Engine, IServiceProvider Provider) BuildPipeline(
            IOptions<CommsSettings> settings)
        {
            var services = new ServiceCollection();
            services.AddSingleton(settings);
            services.AddSingleton(TimeProvider.System);
            services.AddSingleton<IPendingRequestStore, InMemoryPendingRequestStore>();
            var provider = services.BuildServiceProvider();

            var store = provider.GetRequiredService<IPendingRequestStore>();
            var engine = new ApprovalEngine(
                provider.GetRequiredService<IServiceScopeFactory>(),
                new CorrelationTokenService(settings),
                TimeProvider.System);

            return (store, engine, provider);
        }

        private static IOptions<CommsSettings> Settings(
            OnTimeout defaultOnTimeout = OnTimeout.Reject,
            TimeSpan? defaultTimeout = null)
        {
            return Options.Create(new CommsSettings
            {
                DefaultChannel = "telegram",
                SigningKey = "engine-test-signing-key",
                Requests = new RequestOptions
                {
                    DefaultTimeout = defaultTimeout ?? TimeSpan.FromMinutes(5),
                    DefaultOnTimeout = defaultOnTimeout,
                    SweepInterval = TimeSpan.FromMilliseconds(50),
                },
            });
        }

        private static ApprovalRequest Request(string question)
        {
            return new ApprovalRequest
            {
                Question = question,
                ChannelId = "telegram",
                PolicyName = null,
                Severity = Severity.Warning,
                Choices = YesNo.Choices,
            };
        }
    }
}
