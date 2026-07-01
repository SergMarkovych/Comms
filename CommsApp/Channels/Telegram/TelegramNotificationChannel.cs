using Comms.App.Abstractions;
using Comms.Models;
using Microsoft.Extensions.Logging;
using Telegram.Bot;
using Telegram.Bot.Types;
using Telegram.Bot.Types.ReplyMarkups;

namespace Comms.App.Channels.Telegram
{
    public sealed class TelegramNotificationChannel(
        ITelegramBotClient client,
        TelegramChannelOptions options,
        ISentMessageStore sentStore,
        ILogger<TelegramNotificationChannel> logger) : INotificationChannel
    {
        private readonly ChatId _chatId = ParseChatId(options.ChatId);
        private readonly string _channelId = options.ChannelId;

        public async Task SendAsync(NotifyMessage msg, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(msg);

            var sent = await client.SendMessage(
                _chatId, msg.Text, messageThreadId: msg.MessageThreadId, cancellationToken: ct).ConfigureAwait(false);

            await RecordSentAsync(sent, msg.Text, ct).ConfigureAwait(false);
        }

        public async Task AskAsync(ApprovalRequest request, string correlationToken, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(request);

            var keyboard = BuildKeyboard(request.Choices, correlationToken);
            var text = ComposeAskText(request);

            var sent = await client.SendMessage(
                _chatId, text, replyMarkup: keyboard, cancellationToken: ct).ConfigureAwait(false);

            await RecordSentAsync(sent, text, ct).ConfigureAwait(false);
        }

        private async Task RecordSentAsync(Message sent, string text, CancellationToken ct)
        {
            var chatId = sent.Chat?.Id ?? _chatId.Identifier ?? 0L;

            logger.LogInformation(
                "Sent to chat {ChatId}: message_id={MessageId} text={Text}", chatId, sent.MessageId, text);

            try
            {
                await sentStore.RecordAsync(
                    new SentMessage
                    {
                        MessageId = sent.MessageId,
                        ChatId = chatId,
                        ChannelId = _channelId,
                        Text = text,
                    },
                    ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                logger.LogWarning(
                    ex,
                    "Failed to record sent message for chat {ChatId} (message_id={MessageId}); delivery succeeded.",
                    chatId,
                    sent.MessageId);
            }
        }

        internal static string ComposeAskText(ApprovalRequest request)
        {
            var marker = request.Severity switch
            {
                Severity.Critical => "\U0001F534",
                Severity.Warning => "\U0001F7E1",
                _ => "\U0001F7E2",
            };

            var hasAgent = !string.IsNullOrWhiteSpace(request.AgentId);
            var hasTool = !string.IsNullOrWhiteSpace(request.Tool);
            if (!hasAgent && !hasTool)
            {
                return $"{marker} {request.Question}";
            }

            var who = hasAgent && hasTool ? $"{request.AgentId}/{request.Tool}"
                : (hasAgent ? request.AgentId : request.Tool);
            return $"{marker} [{who}]\n{request.Question}";
        }

        private static InlineKeyboardMarkup BuildKeyboard(
            IReadOnlyList<ApprovalOption> choices, string correlationToken)
        {
            var buttons = new InlineKeyboardButton[choices.Count];
            for (var i = 0; i < choices.Count; i++)
            {
                var choice = choices[i];
                buttons[i] = InlineKeyboardButton.WithCallbackData(
                    choice.Label, TelegramCallbackData.Encode(choice, correlationToken));
            }

            return new InlineKeyboardMarkup(buttons);
        }

        private static ChatId ParseChatId(string chatId) =>
            long.TryParse(chatId, out var numeric) ? new ChatId(numeric) : new ChatId(chatId);
    }
}
