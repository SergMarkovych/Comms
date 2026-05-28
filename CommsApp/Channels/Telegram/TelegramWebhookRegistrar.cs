using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Telegram.Bot;
using Telegram.Bot.Types.Enums;

namespace Comms.App.Channels.Telegram
{
    // Registers the webhook with Telegram on startup for a single Webhook-mode channel. Deduped per
    // bot token at registration time (one token = one inbound consumer, ADR-0002), mirroring the
    // long-poll loop. SetWebhook carries the secret token so Telegram echoes it back on every push.
    public sealed class TelegramWebhookRegistrar(
        ITelegramBotClient client,
        TelegramChannelOptions options,
        ILogger<TelegramWebhookRegistrar> logger) : IHostedService
    {
        private static readonly UpdateType[] AllowedUpdates =
            [UpdateType.Message, UpdateType.CallbackQuery];

        public async Task StartAsync(CancellationToken cancellationToken)
        {
            await client.SetWebhook(
                options.WebhookUrl,
                allowedUpdates: AllowedUpdates,
                secretToken: options.WebhookSecretToken,
                cancellationToken: cancellationToken).ConfigureAwait(false);

            // Never log the URL's query/secret or the bot token; the channel id is safe.
            logger.LogInformation("Registered Telegram webhook for channel {ChannelId}.", options.ChannelId);
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
