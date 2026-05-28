using Comms.Types.Configurations;

namespace Comms.App.Channels.Telegram
{
    public sealed class TelegramChannelOptions
    {
        public const string BotTokenKey = "BotToken";
        public const string ChatIdKey = "ChatId";

        public TelegramChannelOptions(string channelId, string botToken, string chatId)
        {
            ChannelId = channelId;
            BotToken = botToken;
            ChatId = chatId;
        }

        public string ChannelId { get; }

        public string BotToken { get; }

        public string ChatId { get; }

        public static bool TryFromChannel(string channelId, ChannelSettings settings, out TelegramChannelOptions options)
        {
            options = null;

            if (settings == null
                || !Enum.TryParse<TelegramTransportMode>(settings.Mode, ignoreCase: true, out _))
            {
                return false;
            }

            settings.Settings.TryGetValue(BotTokenKey, out var botToken);
            settings.Settings.TryGetValue(ChatIdKey, out var chatId);

            if (string.IsNullOrWhiteSpace(botToken) || string.IsNullOrWhiteSpace(chatId))
            {
                return false;
            }

            options = new TelegramChannelOptions(channelId, botToken, chatId);
            return true;
        }
    }
}
