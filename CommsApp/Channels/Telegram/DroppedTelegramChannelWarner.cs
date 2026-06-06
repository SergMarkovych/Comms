using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Comms.App.Channels.Telegram
{
    // Logs a startup warning for every Telegram channel that was configured but dropped
    // during registration because TelegramChannelOptions.TryFromChannel rejected it
    // (missing required settings). The drop is otherwise silent, so an incomplete channel
    // surfaces only as a webhook 401 / no inbound delivery at runtime — i.e. after deploy.
    // This turns that into an obvious warning in the startup logs.
    internal sealed class DroppedTelegramChannelWarner(
        IReadOnlyList<string> droppedChannelIds,
        ILogger<DroppedTelegramChannelWarner> logger) : IHostedService
    {
        public Task StartAsync(CancellationToken cancellationToken)
        {
            foreach (var channelId in droppedChannelIds)
            {
                logger.LogWarning(
                    "Telegram channel '{ChannelId}' was configured but NOT registered: it failed validation. " +
                    "Webhook mode requires BotToken, ChatId, WebhookUrl and WebhookSecretToken; long-poll requires " +
                    "BotToken and ChatId. Inbound delivery and approvals for this channel will not work until the " +
                    "missing settings are supplied.",
                    channelId);
            }

            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
