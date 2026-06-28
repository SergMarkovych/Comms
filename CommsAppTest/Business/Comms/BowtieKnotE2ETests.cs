using Comms.App.Abstractions;
using Comms.App.Business.Comms;
using Comms.App.Channels.Telegram;
using Comms.App.Data.Inbox;
using Comms.App.Engine;
using Comms.Models;
using Comms.Tests.Channels.Telegram;
using Comms.Types.Configurations;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Telegram.Bot.Types;

namespace Comms.Tests.Business.Comms
{
    // End-to-end coverage of the "bowtie knot" -- the correlation mechanism that guarantees the
    // right human answer reaches the right waiter (first reply wins, zero misroute, crash-safe).
    //
    // The engine, store, and correlation token service are the REAL implementations under test.
    // The ONLY fake is the outbound channel, which captures the minted correlation token instead
    // of calling Telegram. The human's tap is replayed through the real inbound path
    // (TelegramUpdateProcessor -> verify -> engine.CompleteAsync -> store compare-and-set), so
    // these tests exercise correlation + verify + first-writer-wins for real.
    //
    // OUT OF SCOPE: the live smoke against a real Telegram bot token (manual taps, real token).
    // Nothing here contacts Telegram.
    [TestClass]
    public class BowtieKnotE2ETests
    {
        // Long enough that a correct resolve always wins the wait; short enough that a genuine
        // 204 (still-pending) test does not stall the suite.
        private static readonly TimeSpan ResolveWait = TimeSpan.FromSeconds(5);

        // ---------- Scenario 1: single-waiter confirm / deny ----------

        [TestMethod]
        public async Task SingleWaiter_HumanTapsConfirm_WaiterResolvesWithConfirm()
        {
            // Retrieve
            using var host = BowtieE2EHost.InMemory();
            var facade = host.GetRequiredService<ICommsFacade>();
            var processor = NewProcessor(host);

            var created = await facade.CreateRequest(Request("Approve production deploy?")).ConfigureAwait(false);
            Assert.IsTrue(created.IsSuccess, "CreateRequest should persist a pending row and ask the channel.");
            var token = DequeueCapturedToken(host, created.Value.RequestId);

            // Capture: the waiter starts BEFORE the tap so it observes a live in-memory resolve.
            var waiter = facade.AwaitAnswer(created.Value.RequestId, ResolveWait);

            // Action: replay the human tapping Confirm through the real inbound path.
            await TapAsync(processor, YesNo.Confirm, token).ConfigureAwait(false);
            var result = await waiter.ConfigureAwait(false);

            // Assert
            var answer = result.Value;
            Assert.IsNotNull(answer, "Waiter should resolve with an Answer, not a 204/null.");
            Assert.AreEqual(created.Value.RequestId, answer.RequestId, "Answer must carry the asked request id.");
            Assert.AreEqual(AnswerOutcome.Answered, answer.Outcome, $"Outcome should be Answered; got {answer.Outcome}.");
            Assert.AreEqual(YesNo.Confirm.Id, answer.SelectedOption.Id,
                $"Waiter must resolve with Confirm; got '{answer.SelectedOption?.Id}'.");
            Assert.IsTrue(answer.IsConfirmed, "A Confirm tap must report IsConfirmed.");
        }

        [TestMethod]
        public async Task SingleWaiter_HumanTapsDeny_WaiterResolvesWithDeny()
        {
            using var host = BowtieE2EHost.InMemory();
            var facade = host.GetRequiredService<ICommsFacade>();
            var processor = NewProcessor(host);

            var created = await facade.CreateRequest(Request("Delete the staging bucket?")).ConfigureAwait(false);
            Assert.IsTrue(created.IsSuccess, "CreateRequest should succeed.");
            var token = DequeueCapturedToken(host, created.Value.RequestId);

            var waiter = facade.AwaitAnswer(created.Value.RequestId, ResolveWait);

            await TapAsync(processor, YesNo.Deny, token).ConfigureAwait(false);
            var result = await waiter.ConfigureAwait(false);

            var answer = result.Value;
            Assert.IsNotNull(answer, "Waiter should resolve with an Answer.");
            Assert.AreEqual(AnswerOutcome.Answered, answer.Outcome, $"Outcome should be Answered; got {answer.Outcome}.");
            Assert.AreEqual(YesNo.Deny.Id, answer.SelectedOption.Id,
                $"Waiter must resolve with Deny; got '{answer.SelectedOption?.Id}'.");
            Assert.IsFalse(answer.IsConfirmed, "A Deny tap must not report IsConfirmed.");
        }

        // ---------- Scenario 2: restart mid-wait resolves from the durable store ----------

        [TestMethod]
        public async Task RestartMidWait_AnswerWrittenAfterRestart_FreshHostRetrievesAnsweredRow()
        {
            // Retrieve: a file-backed SQLite path shared across two host instances.
            var dbPath = Path.Combine(Path.GetTempPath(), $"comms-bowtie-{Guid.NewGuid():N}.db");
            var connectionString = $"Data Source={dbPath}";

            try
            {
                Guid requestId;
                string token;

                // Host #1: create + send the ask. The pending row is now durable on disk.
                using (var host1 = BowtieE2EHost.Sqlite(connectionString))
                {
                    var facade1 = host1.GetRequiredService<ICommsFacade>();
                    var created = await facade1.CreateRequest(Request("Promote build to prod?")).ConfigureAwait(false);
                    Assert.IsTrue(created.IsSuccess, "CreateRequest should persist a durable pending row.");
                    requestId = created.Value.RequestId;
                    token = DequeueCapturedToken(host1, requestId);

                    var status = await facade1.GetStatus(requestId).ConfigureAwait(false);
                    Assert.AreEqual("Pending", status.Value.Status, "Row must be Pending before the restart.");
                }
                // host1 disposed: its ApprovalEngine singleton + in-memory TaskCompletionSource are GONE.
                // The original waiter no longer exists -- exactly the crash scenario.

                // Capture: a brand-new process (host #2) over the SAME backing store. The human's
                // tap arrives now and is written to the durable row via the real inbound path.
                using (var host2 = BowtieE2EHost.Sqlite(connectionString))
                {
                    var processor2 = NewProcessor(host2);
                    var applied = await processor2
                        .HandleInboundAsync(token, YesNo.Confirm.Id, CancellationToken.None)
                        .ConfigureAwait(false);
                    Assert.IsTrue(applied,
                        "The post-restart tap must apply to the durable row (no in-memory waiter exists).");
                }

                // Action / Assert: a THIRD fresh host retrieves the Answered result purely from the row.
                using (var host3 = BowtieE2EHost.Sqlite(connectionString))
                {
                    var facade3 = host3.GetRequiredService<ICommsFacade>();
                    var result = await facade3.AwaitAnswer(requestId, ResolveWait).ConfigureAwait(false);

                    var answer = result.Value;
                    Assert.IsNotNull(answer,
                        "A fresh host must rehydrate the Answer from the durable row, not a lost TCS.");
                    Assert.AreEqual(requestId, answer.RequestId, "Rehydrated answer must carry the request id.");
                    Assert.AreEqual(AnswerOutcome.Answered, answer.Outcome,
                        $"Rehydrated outcome should be Answered; got {answer.Outcome}.");
                    Assert.AreEqual(YesNo.Confirm.Id, answer.SelectedOption.Id,
                        $"Rehydrated selection should be Confirm; got '{answer.SelectedOption?.Id}'.");
                }
            }
            finally
            {
                Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
                if (File.Exists(dbPath))
                {
                    File.Delete(dbPath);
                }
            }
        }

        // ---------- Scenario 3: two concurrent asks -> two distinct correct answers, ZERO misroute ----------

        [TestMethod]
        public async Task TwoConcurrentAsks_ConfirmAndDeny_EachWaiterGetsItsOwnAnswer_NoMisroute()
        {
            using var host = BowtieE2EHost.InMemory();
            var facade = host.GetRequiredService<ICommsFacade>();
            var processor = NewProcessor(host);

            // Retrieve: issue the two asks genuinely concurrently.
            var createTaskR1 = facade.CreateRequest(Request("R1: approve refund?"));
            var createTaskR2 = facade.CreateRequest(Request("R2: approve chargeback?"));
            var creations = await Task.WhenAll(createTaskR1, createTaskR2).ConfigureAwait(false);

            var r1 = creations[0];
            var r2 = creations[1];
            Assert.IsTrue(r1.IsSuccess && r2.IsSuccess, "Both concurrent asks should be created.");
            Assert.AreNotEqual(r1.Value.RequestId, r2.Value.RequestId, "The two asks must have distinct request ids.");

            // Capture each request's own minted correlation token (the misroute guard's pivot).
            var tokenR1 = DequeueCapturedToken(host, r1.Value.RequestId);
            var tokenR2 = DequeueCapturedToken(host, r2.Value.RequestId);
            Assert.AreNotEqual(tokenR1, tokenR2, "Distinct requests must mint distinct correlation tokens.");

            // Two waiters, started concurrently, one per request.
            var waiter1 = facade.AwaitAnswer(r1.Value.RequestId, ResolveWait);
            var waiter2 = facade.AwaitAnswer(r2.Value.RequestId, ResolveWait);

            // Action: tap R1=Confirm and R2=Deny concurrently. If correlation leaks, a waiter
            // would receive the OTHER request's answer.
            await Task.WhenAll(
                TapAsync(processor, YesNo.Confirm, tokenR1),
                TapAsync(processor, YesNo.Deny, tokenR2)).ConfigureAwait(false);

            var results = await Task.WhenAll(waiter1, waiter2).ConfigureAwait(false);

            // Assert: each waiter resolves with ITS OWN request id and the answer tapped for IT.
            var answer1 = results[0].Value;
            var answer2 = results[1].Value;
            Assert.IsNotNull(answer1, "Waiter 1 should resolve.");
            Assert.IsNotNull(answer2, "Waiter 2 should resolve.");

            Assert.AreEqual(r1.Value.RequestId, answer1.RequestId,
                "Waiter 1 must receive R1's answer, not R2's (misroute guard).");
            Assert.AreEqual(YesNo.Confirm.Id, answer1.SelectedOption.Id,
                $"Waiter 1 (R1) must resolve with Confirm; got '{answer1.SelectedOption?.Id}'.");

            Assert.AreEqual(r2.Value.RequestId, answer2.RequestId,
                "Waiter 2 must receive R2's answer, not R1's (misroute guard).");
            Assert.AreEqual(YesNo.Deny.Id, answer2.SelectedOption.Id,
                $"Waiter 2 (R2) must resolve with Deny; got '{answer2.SelectedOption?.Id}'.");

            // The crossover must NEVER happen.
            Assert.AreNotEqual(answer1.SelectedOption.Id, answer2.SelectedOption.Id,
                "The two distinct taps (Confirm vs Deny) must not collapse to the same answer.");
        }

        // ---------- Scenario 4a: duplicate tap (same token twice) -> first wins, second no-op ----------

        [TestMethod]
        public async Task DuplicateTap_SameToken_FirstWins_SecondIsLoggedNoOp_AnswerUnchanged()
        {
            using var host = BowtieE2EHost.InMemory();
            var facade = host.GetRequiredService<ICommsFacade>();
            var processor = NewProcessor(host);

            var created = await facade.CreateRequest(Request("Approve once?")).ConfigureAwait(false);
            var token = DequeueCapturedToken(host, created.Value.RequestId);

            // First tap (Confirm) applies; the second tap (Deny) on the SAME token must be a no-op.
            var firstApplied = await processor
                .HandleInboundAsync(token, YesNo.Confirm.Id, CancellationToken.None).ConfigureAwait(false);
            var secondApplied = await processor
                .HandleInboundAsync(token, YesNo.Deny.Id, CancellationToken.None).ConfigureAwait(false);

            Assert.IsTrue(firstApplied, "First tap should apply the answer.");
            Assert.IsFalse(secondApplied, "Second (duplicate) tap must be a no-op against the resolved row.");

            var status = await facade.GetStatus(created.Value.RequestId).ConfigureAwait(false);
            Assert.AreEqual("Answered", status.Value.Status, "Row stays Answered after the duplicate tap.");
            Assert.AreEqual(YesNo.Confirm.Id, status.Value.Answer.SelectedOption.Id,
                "The first writer's Confirm must stand; the late Deny must not overwrite it.");
        }

        // ---------- Scenario 4b: late tap after already Answered -> no-op ----------

        [TestMethod]
        public async Task LateTap_AfterWaiterAlreadyResolved_IsNoOp_AnswerUnchanged()
        {
            using var host = BowtieE2EHost.InMemory();
            var facade = host.GetRequiredService<ICommsFacade>();
            var processor = NewProcessor(host);

            var created = await facade.CreateRequest(Request("Approve then ignore?")).ConfigureAwait(false);
            var token = DequeueCapturedToken(host, created.Value.RequestId);

            // The waiter resolves on the first tap.
            var waiter = facade.AwaitAnswer(created.Value.RequestId, ResolveWait);
            await TapAsync(processor, YesNo.Confirm, token).ConfigureAwait(false);
            var resolved = await waiter.ConfigureAwait(false);
            Assert.AreEqual(YesNo.Confirm.Id, resolved.Value.SelectedOption.Id, "Waiter resolves with Confirm.");

            // A late tap arrives well after the row is Answered.
            var lateApplied = await processor
                .HandleInboundAsync(token, YesNo.Deny.Id, CancellationToken.None).ConfigureAwait(false);

            Assert.IsFalse(lateApplied, "A late tap after the row is Answered must be a no-op.");
            var status = await facade.GetStatus(created.Value.RequestId).ConfigureAwait(false);
            Assert.AreEqual("Answered", status.Value.Status, "Row remains Answered.");
            Assert.AreEqual(YesNo.Confirm.Id, status.Value.Answer.SelectedOption.Id,
                "The original Confirm must remain; the late Deny must not overwrite it.");
        }

        // ---------- Scenario 4c: timeout -> sweeper applies OnTimeout (fail-closed), late tap no-op ----------

        [TestMethod]
        public async Task Timeout_NoAnswer_SweeperFailsClosedToDeny_AndSubsequentLateTapIsNoOp()
        {
            // A zero default timeout means the row is past its deadline the instant it is created,
            // so a single explicit sweep resolves it without any wall-clock sleep.
            using var host = BowtieE2EHost.InMemory(
                defaultTimeout: TimeSpan.Zero, defaultOnTimeout: OnTimeout.Reject);
            var facade = host.GetRequiredService<ICommsFacade>();
            var processor = NewProcessor(host);

            var created = await facade.CreateRequest(Request("Delete production database?")).ConfigureAwait(false);
            var token = DequeueCapturedToken(host, created.Value.RequestId);

            // Action: the sweeper observes the past-deadline row and applies the fail-closed default.
            await host.Sweeper.SweepOnceAsync(CancellationToken.None).ConfigureAwait(false);

            var afterSweep = await facade.AwaitAnswer(created.Value.RequestId, ResolveWait).ConfigureAwait(false);
            var answer = afterSweep.Value;
            Assert.IsNotNull(answer, "After the sweep the request must be resolved, not still pending.");
            Assert.AreEqual(AnswerOutcome.TimedOut, answer.Outcome,
                $"A swept request should have outcome TimedOut; got {answer.Outcome}.");
            Assert.AreEqual(YesNo.Deny.Id, answer.SelectedOption.Id,
                $"Fail-closed (Reject) must resolve to Deny; got '{answer.SelectedOption?.Id}'.");
            Assert.IsFalse(answer.IsConfirmed, "A fail-closed timeout must never be confirmed.");

            // A late tap arriving after the timeout-resolution must be a no-op.
            var lateApplied = await processor
                .HandleInboundAsync(token, YesNo.Confirm.Id, CancellationToken.None).ConfigureAwait(false);

            Assert.IsFalse(lateApplied, "A late tap after a timeout-resolution must be a no-op.");
            var status = await facade.GetStatus(created.Value.RequestId).ConfigureAwait(false);
            Assert.AreEqual("TimedOut", status.Value.Status, "Row stays TimedOut after the late tap.");
            Assert.AreEqual(YesNo.Deny.Id, status.Value.Answer.SelectedOption.Id,
                "The fail-closed Deny must stand; the late Confirm must not flip it.");
        }

        // ---------- Helpers ----------

        // Replays a human tap through the REAL inbound path: a crafted Telegram callback_query
        // carrying the captured correlation token -> decode -> verify -> engine.CompleteAsync ->
        // store compare-and-set. This exercises the same verify + first-writer-wins logic the
        // live bot drives.
        private static Task TapAsync(TelegramUpdateProcessor processor, ApprovalOption option, string token)
        {
            var update = new Update
            {
                CallbackQuery = new CallbackQuery
                {
                    Id = "cb-" + Guid.NewGuid().ToString("N"),
                    Data = TelegramCallbackData.Encode(option, token),
                    From = new User { Id = 1, FirstName = "tester" },
                },
            };

            var client = new FakeTelegramBotClient();
            return processor.ProcessUpdateAsync(update, client, ownerChatId: "1", channelId: "test-channel", CancellationToken.None);
        }

        private static TelegramUpdateProcessor NewProcessor(BowtieE2EHost host) =>
            new(
                host.GetRequiredService<IApprovalEngine>(),
                host.GetRequiredService<ICorrelationTokenService>(),
                new InMemoryInboxStore(TimeProvider.System),
                NullLogger<TelegramUpdateProcessor>.Instance);

        // Pulls the captured (request, token) the fake channel recorded for this ask, asserts the
        // request id matches, and returns the minted correlation token the test will replay.
        private static string DequeueCapturedToken(BowtieE2EHost host, Guid requestId)
        {
            Assert.IsTrue(host.FakeChannel.Asked.TryDequeue(out var asked),
                "The fake outbound channel should have captured exactly one ask.");
            Assert.AreEqual(requestId, asked.Request.RequestId,
                "The captured ask must correspond to the created request.");
            Assert.AreEqual(2, asked.Request.Choices.Count,
                "The captured ask must carry the offered options (Confirm/Deny).");
            return asked.Token;
        }

        private static ApprovalRequest Request(string question) =>
            new()
            {
                Question = question,
                ChannelId = BowtieE2EHost.ChannelId,
                Choices = YesNo.Choices,
                Severity = Severity.Warning,
            };
    }
}
