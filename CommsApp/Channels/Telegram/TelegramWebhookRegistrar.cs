using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Telegram.Bot;
using Telegram.Bot.Types.Enums;

namespace Comms.App.Channels.Telegram
{
    // Registers the webhook with Telegram on startup for a single Webhook-mode channel. Deduped per
    // bot token at registration time (one token = one inbound consumer, ADR-0002), mirroring the
    // long-poll loop. SetWebhook carries the secret token so Telegram echoes it back on every push.
    //
    // Registration is fail-degraded: StartAsync never blocks on or throws from SetWebhook, so a bad
    // bot token or a transient Telegram blip on one channel can no longer take down the whole host
    // (HTTP API, every other channel, the HITL wait/resume engine). It retries with bounded
    // exponential backoff until success or shutdown, so an operator can set the token post-deploy and
    // the webhook self-registers without a restart.
    public sealed class TelegramWebhookRegistrar : IHostedService
    {
        private static readonly UpdateType[] AllowedUpdates =
            [UpdateType.Message, UpdateType.CallbackQuery];

        private readonly ITelegramBotClient client;
        private readonly TelegramChannelOptions options;
        private readonly ILogger<TelegramWebhookRegistrar> logger;
        private readonly TimeSpan initialBackoff;
        private readonly double backoffFactor;
        private readonly TimeSpan maxBackoff;

        private CancellationTokenSource cts;
        private Task registrationTask;

        public TelegramWebhookRegistrar(
            ITelegramBotClient client,
            TelegramChannelOptions options,
            ILogger<TelegramWebhookRegistrar> logger,
            TimeSpan? initialBackoff = null,
            double backoffFactor = 2.0,
            TimeSpan? maxBackoff = null)
        {
            this.client = client;
            this.options = options;
            this.logger = logger;
            this.initialBackoff = initialBackoff ?? TimeSpan.FromSeconds(2);
            this.backoffFactor = backoffFactor;
            this.maxBackoff = maxBackoff ?? TimeSpan.FromSeconds(60);
        }

        // The registration loop's Task; exposed for deterministic awaiting in tests.
        internal Task RegistrationTask => registrationTask;

        public Task StartAsync(CancellationToken cancellationToken)
        {
            cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

            // Fire-and-store: startup must never block on or throw from registration. A single
            // channel's webhook failure must not bring down the host.
            registrationTask = RegisterWithRetryAsync(cts.Token);

            return Task.CompletedTask;
        }

        public async Task StopAsync(CancellationToken cancellationToken)
        {
            if (cts != null)
            {
                cts.Cancel();
            }

            if (registrationTask != null)
            {
                try
                {
                    // VSTHRD003: registrationTask is started by this instance in StartAsync, so the
                    // cross-thread-ownership deadlock the rule guards against does not apply; we await
                    // it on shutdown only to observe completion and swallow the cancellation.
#pragma warning disable VSTHRD003
                    await registrationTask.ConfigureAwait(false);
#pragma warning restore VSTHRD003
                }
                catch (OperationCanceledException)
                {
                    // Expected when shutdown cancels an in-flight attempt or backoff delay.
                }
            }

            cts?.Dispose();
        }

        private async Task RegisterWithRetryAsync(CancellationToken cancellationToken)
        {
            var backoff = initialBackoff;

            while (true)
            {
                try
                {
                    await client.SetWebhook(
                        options.WebhookUrl,
                        allowedUpdates: AllowedUpdates,
                        secretToken: options.WebhookSecretToken,
                        cancellationToken: cancellationToken).ConfigureAwait(false);

                    // Never log the URL's query/secret or the bot token; the channel id is safe.
                    logger.LogInformation(
                        "Registered Telegram webhook for channel {ChannelId}.", options.ChannelId);
                    return;
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (Exception ex)
                {
                    // Never log the URL's query/secret or the bot token; the channel id is safe.
                    logger.LogWarning(
                        ex,
                        "Failed to register Telegram webhook for channel {ChannelId}; retrying in {BackoffSeconds:0.###}s.",
                        options.ChannelId,
                        backoff.TotalSeconds);

                    try
                    {
                        await Task.Delay(backoff, cancellationToken).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        return;
                    }

                    var nextTicks = backoff.Ticks * backoffFactor;
                    backoff = nextTicks >= maxBackoff.Ticks
                        ? maxBackoff
                        : TimeSpan.FromTicks((long)nextTicks);
                }
            }
        }
    }
}
