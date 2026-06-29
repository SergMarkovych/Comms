using Comms.App.Abstractions;
using Comms.App.Constants;
using Comms.Messages;
using Telegram.Bot;
using Telegram.Bot.Types;

namespace Comms.App.Channels.Telegram
{
    public sealed class TelegramForumTopicService(
        ITelegramBotClient client,
        TelegramChannelOptions options) : IForumTopicService
    {
        private readonly ChatId _chatId = ParseChatId(options.ChatId);
        private readonly bool _supportsTopics = options.SupportsTopics;

        public async Task<Result<int>> CreateAsync(string name, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                return Result<int>.Fail("ERRTOP001", ErrorMessages.GenericError);
            }

            if (!_supportsTopics)
            {
                // DM (or any non-topic) channel: no forum topic; report success with no thread so the
                // caller addresses the run in the chat directly rather than failing.
                return Result<int>.Ok(0);
            }

            try
            {
                var topic = await client.CreateForumTopic(_chatId, name, cancellationToken: ct)
                    .ConfigureAwait(false);
                return Result<int>.Ok(topic.MessageThreadId);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return Result<int>.Fail("ERRTOP002", ErrorMessages.GenericError);
            }
        }

        public async Task<Result> CloseAsync(int messageThreadId, CancellationToken ct)
        {
            if (!_supportsTopics)
            {
                return Result.Ok();
            }

            try
            {
                await client.CloseForumTopic(_chatId, messageThreadId, ct).ConfigureAwait(false);
                return Result.Ok();
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return Result.Fail("ERRTOP003", ErrorMessages.GenericError);
            }
        }

        private static ChatId ParseChatId(string chatId) =>
            long.TryParse(chatId, out var numeric) ? new ChatId(numeric) : new ChatId(chatId);
    }
}
