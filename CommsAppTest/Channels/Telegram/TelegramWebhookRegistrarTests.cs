using System.Collections.Concurrent;
using Comms.App.Channels.Telegram;
using Comms.Types.Configurations;
using Microsoft.Extensions.Logging;
using Telegram.Bot;
using Telegram.Bot.Args;
using Telegram.Bot.Exceptions;
using Telegram.Bot.Requests.Abstractions;
using Telegram.Bot.Types;

namespace Comms.Tests.Channels.Telegram
{
    // The registrar is fail-degraded (AB#328): StartAsync must never block on or throw from
    // SetWebhook, and a failing registration retries with bounded backoff until success or
    // shutdown. These tests drive SetWebhook (an extension method delegating to the single
    // SendRequest<bool> interface call) through a scripted stub and assert the loop's behaviour
    // deterministically via the exposed RegistrationTask.
    [TestClass]
    public class TelegramWebhookRegistrarTests
    {
        private const string ChannelId = "telegram";

        private static readonly TimeSpan TinyBackoff = TimeSpan.FromMilliseconds(5);

        [TestMethod]
        public async Task StartAsync_SetWebhookSucceeds_RegistersOnce_AndLogsInformation()
        {
            // Retrieve
            var client = new ScriptedWebhookBotClient(failures: 0);
            var logger = new CapturingLogger<TelegramWebhookRegistrar>();
            var registrar = NewRegistrar(client, logger);

            // Capture
            await registrar.StartAsync(CancellationToken.None).ConfigureAwait(false);
            await registrar.RegistrationTask.ConfigureAwait(false);

            // Action / Assert
            Assert.AreEqual(1, client.SetWebhookCalls, "A successful registration must call SetWebhook exactly once.");
            Assert.IsTrue(
                logger.Entries.Any(e => e.Level == LogLevel.Information),
                "A successful registration must emit an Information log.");

            await registrar.StopAsync(CancellationToken.None).ConfigureAwait(false);
        }

        [TestMethod]
        public async Task StartAsync_SetWebhookAlwaysFails_DoesNotThrow_RetriesThenCancelsCleanly()
        {
            // Retrieve
            var client = new ScriptedWebhookBotClient(failures: int.MaxValue);
            var logger = new CapturingLogger<TelegramWebhookRegistrar>();
            var registrar = NewRegistrar(client, logger);

            // Capture: StartAsync must return without throwing even though every attempt fails.
            await registrar.StartAsync(CancellationToken.None).ConfigureAwait(false);

            // Wait deterministically for at least two attempts (proves the retry loop runs).
            await client.WaitForCallsAsync(2).ConfigureAwait(false);

            // Action: shutdown cancels the loop.
            await registrar.StopAsync(CancellationToken.None).ConfigureAwait(false);

            // Assert
            Assert.IsTrue(client.SetWebhookCalls >= 2, "A failing registration must retry (>= 2 attempts observed).");
            Assert.IsTrue(registrar.RegistrationTask.IsCompleted, "Cancellation must let the registration task complete.");
            Assert.IsFalse(registrar.RegistrationTask.IsFaulted, "The registration task must not surface an unobserved exception.");
            Assert.IsTrue(
                logger.Entries.Any(e => e.Level == LogLevel.Warning),
                "Every failed attempt must log a Warning (failures are never swallowed silently).");
        }

        [TestMethod]
        public async Task StartAsync_SetWebhookFailsThenSucceeds_RegistersTwice_AndStopsAfterSuccess()
        {
            // Retrieve
            var client = new ScriptedWebhookBotClient(failures: 1);
            var logger = new CapturingLogger<TelegramWebhookRegistrar>();
            var registrar = NewRegistrar(client, logger);

            // Capture
            await registrar.StartAsync(CancellationToken.None).ConfigureAwait(false);
            await registrar.RegistrationTask.ConfigureAwait(false);

            // Action / Assert
            Assert.AreEqual(2, client.SetWebhookCalls, "One failure then success must yield exactly two attempts.");
            Assert.IsTrue(
                logger.Entries.Any(e => e.Level == LogLevel.Information),
                "The eventual success must emit an Information log.");
            Assert.IsTrue(
                logger.Entries.Any(e => e.Level == LogLevel.Warning),
                "The first failure must emit a Warning.");

            await registrar.StopAsync(CancellationToken.None).ConfigureAwait(false);
        }

        private static TelegramWebhookRegistrar NewRegistrar(
            ScriptedWebhookBotClient client, CapturingLogger<TelegramWebhookRegistrar> logger) =>
            new(
                client,
                new TelegramChannelOptions(
                    ChannelId,
                    botToken: "123456:ABC-DEF1234ghIkl-zyx57W2v1u123ew11",
                    chatId: "1",
                    TelegramTransportMode.Webhook,
                    webhookUrl: "https://example.test/webhook/telegram/" + ChannelId,
                    webhookSecretToken: "s3cr3t"),
                logger,
                initialBackoff: TinyBackoff,
                backoffFactor: 2.0,
                maxBackoff: TimeSpan.FromMilliseconds(20));

        // Scripts the single SendRequest<bool> interface call (SetWebhook is an extension method that
        // delegates to it): throws an ApiRequestException for the first `failures` calls, then succeeds.
        private sealed class ScriptedWebhookBotClient : ITelegramBotClient
        {
            private readonly int failures;
            private int calls;
            private readonly ConcurrentDictionary<int, TaskCompletionSource> waiters = new();

            public ScriptedWebhookBotClient(int failures) => this.failures = failures;

            public int SetWebhookCalls => Volatile.Read(ref calls);

            // Completes once at least `target` SetWebhook calls have been recorded.
            public Task WaitForCallsAsync(int target)
            {
                var tcs = waiters.GetOrAdd(target, _ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
                if (SetWebhookCalls >= target)
                {
                    tcs.TrySetResult();
                }

                return tcs.Task;
            }

            public Task<TResponse> SendRequest<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default)
            {
                var n = Interlocked.Increment(ref calls);

                foreach (var (target, tcs) in waiters)
                {
                    if (n >= target)
                    {
                        tcs.TrySetResult();
                    }
                }

                if (n <= failures)
                {
                    throw new ApiRequestException("Unauthorized: bot token is invalid", 401);
                }

                // SetWebhook returns bool; hand back true so the awaiting extension method completes.
                object result = typeof(TResponse) == typeof(bool) ? true : default(TResponse);
                return Task.FromResult((TResponse)result);
            }

            public bool LocalBotServer => false;

            public long BotId => 1;

            public TimeSpan Timeout { get; set; } = TimeSpan.FromMinutes(1);

            public IExceptionParser ExceptionsParser { get; set; }

            public event AsyncEventHandler<ApiRequestEventArgs> OnMakingApiRequest { add { } remove { } }

            public event AsyncEventHandler<ApiResponseEventArgs> OnApiResponseReceived { add { } remove { } }

            public Task<bool> TestApi(CancellationToken cancellationToken = default) => Task.FromResult(true);

            public Task DownloadFile(string filePath, Stream destination, CancellationToken cancellationToken = default) =>
                Task.CompletedTask;

            public Task DownloadFile(TGFile file, Stream destination, CancellationToken cancellationToken = default) =>
                Task.CompletedTask;
        }

        // Minimal capturing logger: the production registrar's only observable contract here is the
        // log level it emits per outcome (Information on success, Warning per failure).
        private sealed class CapturingLogger<T> : ILogger<T>
        {
            public ConcurrentQueue<(LogLevel Level, string Message)> Entries { get; } = new();

            public IDisposable BeginScope<TState>(TState state) => NullScope.Instance;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(
                LogLevel logLevel,
                EventId eventId,
                TState state,
                Exception exception,
                Func<TState, Exception, string> formatter) =>
                Entries.Enqueue((logLevel, formatter(state, exception)));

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
