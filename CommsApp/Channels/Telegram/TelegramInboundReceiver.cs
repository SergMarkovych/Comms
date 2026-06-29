using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Telegram.Bot;
using Telegram.Bot.Polling;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;

namespace Comms.App.Channels.Telegram
{
    public sealed class TelegramInboundReceiver(
        ITelegramBotClient client,
        ITelegramUpdateProcessor processor,
        TelegramChannelOptions channelOptions,
        ILogger<TelegramInboundReceiver> logger) : BackgroundService, IUpdateHandler
    {
        protected override Task ExecuteAsync(CancellationToken stoppingToken)
        {
            // One long-poll loop per bot token (one token = one inbound consumer). Callback queries
            // carry approval answers; messages carry the owner's /goal /answer /control inbound
            // (ADR-0007), gated by ChatId authz in the processor — so we ask for both.
            var options = new ReceiverOptions
            {
                AllowedUpdates = [UpdateType.Message, UpdateType.CallbackQuery],
                DropPendingUpdates = false,
            };

            client.StartReceiving(this, options, stoppingToken);
            return Task.CompletedTask;
        }

        public Task HandleUpdateAsync(ITelegramBotClient botClient, Update update, CancellationToken cancellationToken) =>
            processor.ProcessUpdateAsync(update, botClient, channelOptions.ChatId, channelOptions.ChannelId, cancellationToken);

        public Task HandleErrorAsync(
            ITelegramBotClient botClient,
            Exception exception,
            HandleErrorSource source,
            CancellationToken cancellationToken)
        {
            logger.LogError(exception, "Telegram long-poll receiver error ({Source}).", source);
            return Task.CompletedTask;
        }
    }
}
