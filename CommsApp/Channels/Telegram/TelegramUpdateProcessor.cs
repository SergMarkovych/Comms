using Comms.App.Abstractions;
using Comms.App.Engine;
using Comms.Models;
using Microsoft.Extensions.Logging;
using Telegram.Bot;
using Telegram.Bot.Types;

namespace Comms.App.Channels.Telegram
{
    public sealed class TelegramUpdateProcessor(
        IApprovalEngine engine,
        ICorrelationTokenService tokenService,
        ILogger<TelegramUpdateProcessor> logger) : ITelegramUpdateProcessor, IInboundReceiver
    {
        public async Task ProcessUpdateAsync(Update update, ITelegramBotClient client, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(client);

            var callback = update?.CallbackQuery;
            if (callback == null)
            {
                // Only callback queries carry approval answers. Any other update type is a logged
                // no-op so behaviour matches the long-poll path that only asked for CallbackQuery.
                logger.LogDebug("Ignored non-callback Telegram update.");
                return;
            }

            if (TelegramCallbackData.TryDecode(callback.Data, out var option, out var correlationToken))
            {
                await HandleInboundAsync(correlationToken, option.Id, ct).ConfigureAwait(false);
            }
            else
            {
                logger.LogWarning("Discarded Telegram callback with unparseable callback_data.");
            }

            // Always answer within 10s so the button stops spinning, even on a no-op / rejected token.
            await client.AnswerCallbackQuery(callback.Id, cancellationToken: ct).ConfigureAwait(false);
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
