using Comms.App.Abstractions;
using Comms.App.Engine;
using Comms.Models;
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
        IApprovalEngine engine,
        ICorrelationTokenService tokenService,
        ILogger<TelegramInboundReceiver> logger) : BackgroundService, IInboundReceiver, IUpdateHandler
    {
        protected override Task ExecuteAsync(CancellationToken stoppingToken)
        {
            // One long-poll loop per bot token (one token = one inbound consumer). Only
            // callback queries carry approval answers, so that is all we ask Telegram to deliver.
            var options = new ReceiverOptions
            {
                AllowedUpdates = [UpdateType.CallbackQuery],
                DropPendingUpdates = false,
            };

            client.StartReceiving(this, options, stoppingToken);
            return Task.CompletedTask;
        }

        public async Task HandleUpdateAsync(ITelegramBotClient botClient, Update update, CancellationToken cancellationToken)
        {
            var callback = update?.CallbackQuery;
            if (callback == null)
            {
                return;
            }

            if (TelegramCallbackData.TryDecode(callback.Data, out var option, out var correlationToken))
            {
                await HandleInboundAsync(correlationToken, option.Id, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                logger.LogWarning("Discarded Telegram callback with unparseable callback_data.");
            }

            // Always answer within 10s so the button stops spinning, even on a no-op / rejected token.
            await botClient.AnswerCallbackQuery(callback.Id, cancellationToken: cancellationToken).ConfigureAwait(false);
        }

        public Task HandleErrorAsync(
            ITelegramBotClient botClient,
            Exception exception,
            HandleErrorSource source,
            CancellationToken cancellationToken)
        {
            logger.LogError(exception, "Telegram long-poll receiver error ({Source}).", source);
            return Task.CompletedTask;
        }

        public async Task<bool> HandleInboundAsync(string correlationToken, string selectedOptionId, CancellationToken ct)
        {
            if (!tokenService.TryVerify(correlationToken, out _))
            {
                logger.LogWarning("Discarded inbound reply with an unverifiable correlation token.");
                return false;
            }

            var option = OptionFor(selectedOptionId);
            if (option == null)
            {
                logger.LogWarning("Discarded inbound reply with unknown option id {OptionId}.", selectedOptionId);
                return false;
            }

            return await engine.CompleteAsync(correlationToken, option, ct).ConfigureAwait(false);
        }

        private static ApprovalOption OptionFor(string selectedOptionId)
        {
            if (string.Equals(selectedOptionId, YesNo.Confirm.Id, StringComparison.Ordinal))
            {
                return YesNo.Confirm;
            }

            if (string.Equals(selectedOptionId, YesNo.Deny.Id, StringComparison.Ordinal))
            {
                return YesNo.Deny;
            }

            return null;
        }
    }
}
