using Comms.App.Abstractions;
using Comms.Models;
using Telegram.Bot;
using Telegram.Bot.Types;
using Telegram.Bot.Types.ReplyMarkups;

namespace Comms.App.Channels.Telegram
{
    public sealed class TelegramNotificationChannel(
        ITelegramBotClient client,
        TelegramChannelOptions options) : INotificationChannel
    {
        private readonly ChatId _chatId = ParseChatId(options.ChatId);

        public Task SendAsync(NotifyMessage msg, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(msg);

            return client.SendMessage(_chatId, msg.Text, cancellationToken: ct);
        }

        public Task AskAsync(ApprovalRequest request, string correlationToken, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(request);

            var keyboard = BuildKeyboard(request.Choices, correlationToken);

            return client.SendMessage(_chatId, request.Question, replyMarkup: keyboard, cancellationToken: ct);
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
