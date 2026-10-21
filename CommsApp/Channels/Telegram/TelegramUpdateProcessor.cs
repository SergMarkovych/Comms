using System.Globalization;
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
        IInboxStore inbox,
        ILogger<TelegramUpdateProcessor> logger) : ITelegramUpdateProcessor, IInboundReceiver
    {
        public async Task ProcessUpdateAsync(Update update, ITelegramBotClient client, string ownerChatId, string channelId, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(client);

            var message = update?.Message;
            if (message != null)
            {
                await HandleOwnerMessageAsync(message, ownerChatId, channelId, ct).ConfigureAwait(false);
                return;
            }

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

        // The inbound owner->AQueen path (ADR-0007). ChatId-only authz is the load-bearing control:
        // a message is enqueued ONLY when its chat id equals the channel's configured owner chat id.
        // Identity is taken from the Telegram-attested chat id, never from the message text.
        private async Task HandleOwnerMessageAsync(Message message, string ownerChatId, string channelId, CancellationToken ct)
        {
            if (!IsFromOwner(message, ownerChatId))
            {
                // A non-owner (or unparseable owner config) message is dropped before any parsing or
                // enqueue. Log the rejected chat id only — never the text, which is untrusted.
                logger.LogWarning(
                    "Rejected Telegram message from non-owner chat {ChatId}.", message.Chat?.Id);
                return;
            }

            if (!TelegramMessageParser.TryParse(message.Text, out var kind, out var text))
            {
                logger.LogDebug("Ignored owner Telegram message with no recognized verb.");
                return;
            }

            // One forum topic per run (ADR-0007): the thread id addresses the run the message replies
            // to. Absent (a /goal opening a new run), mint a fresh run id. RunId stays a string.
            var runId = message.MessageThreadId is { } threadId
                ? threadId.ToString(CultureInfo.InvariantCulture)
                : TelegramMessageParser.NewRunId();

            // AB#840: outside a topic, "/answer <shortId> <text>" may name its run. RunShortId is only a
            // hint; Text stays exactly as typed so a false positive ("/answer 123456 is the PIN") or a
            // consumer that ignores the hint never sees a mangled answer. Inside a topic the thread
            // already pins the run, so no hint is set.
            string runShortId = null;
            if (kind == InboundKind.Answer
                && message.MessageThreadId is null
                && TelegramMessageParser.TryExtractRunShortId(text, out var shortId))
            {
                runShortId = shortId;
            }

            await inbox.EnqueueAsync(
                new InboundMessage
                {
                    RunId = runId,
                    Kind = kind,
                    Text = text,
                    MessageThreadId = message.MessageThreadId,
                    ChannelId = channelId,
                    RunShortId = runShortId,
                },
                ct).ConfigureAwait(false);

            logger.LogInformation(
                "Enqueued owner inbound {Kind} for run {RunId} (short id {RunShortId}).", kind, runId, runShortId);
        }

        // Exact numeric compare against the configured owner chat id. Parsing both sides to long
        // avoids string-format drift (e.g. leading zeros / whitespace) deciding identity, and a
        // FixedTimeEquals on the canonical decimal text removes early-exit timing on the compare.
        private static bool IsFromOwner(Message message, string ownerChatId)
        {
            if (message.Chat == null
                || !long.TryParse(
                    ownerChatId,
                    NumberStyles.Integer,
                    CultureInfo.InvariantCulture,
                    out var ownerId))
            {
                return false;
            }

            var ownerText = ownerId.ToString(CultureInfo.InvariantCulture);
            var senderText = message.Chat.Id.ToString(CultureInfo.InvariantCulture);
            return System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(
                System.Text.Encoding.UTF8.GetBytes(ownerText),
                System.Text.Encoding.UTF8.GetBytes(senderText));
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
