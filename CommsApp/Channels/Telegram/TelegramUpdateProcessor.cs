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

            string toast;
            if (TelegramCallbackData.TryDecode(callback.Data, out var option, out var correlationToken))
            {
                var completed = await HandleInboundAsync(correlationToken, option.Id, ct).ConfigureAwait(false);
                toast = completed ? $"Recorded: {option.Label}" : "This request was already answered or has expired.";

                if (completed && callback.Message is not null)
                {
                    // Persistent feedback for the human: show the chosen option and drop the buttons so an
                    // answered message can't be tapped again. Best-effort; must never fail the answer.
                    try
                    {
                        await client.EditMessageText(
                            callback.Message.Chat.Id,
                            callback.Message.MessageId,
                            $"{callback.Message.Text}\n\nYou chose: {option.Label}",
                            cancellationToken: ct).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        logger.LogDebug(ex, "Could not edit answered message.");
                    }
                }
            }
            else
            {
                toast = "Unrecognized response.";
                logger.LogWarning("Discarded Telegram callback with unparseable callback_data.");
            }

            // Always answer within 10s so the button stops spinning and the human sees a confirmation.
            await client.AnswerCallbackQuery(callback.Id, text: toast, cancellationToken: ct).ConfigureAwait(false);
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
