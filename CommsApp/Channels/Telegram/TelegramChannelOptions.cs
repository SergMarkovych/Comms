using Comms.Types.Configurations;

namespace Comms.App.Channels.Telegram
{
    public sealed class TelegramChannelOptions
    {
        public const string BotTokenKey = "BotToken";
        public const string ChatIdKey = "ChatId";
        public const string WebhookUrlKey = "WebhookUrl";
        public const string WebhookSecretTokenKey = "WebhookSecretToken";

        public TelegramChannelOptions(
            string channelId,
            string botToken,
            string chatId,
            TelegramTransportMode mode = TelegramTransportMode.LongPoll,
            string webhookUrl = null,
            string webhookSecretToken = null)
        {
            ChannelId = channelId;
            BotToken = botToken;
            ChatId = chatId;
            Mode = mode;
            WebhookUrl = webhookUrl;
            WebhookSecretToken = webhookSecretToken;
        }

        public string ChannelId { get; }

        public string BotToken { get; }

        public string ChatId { get; }

        public TelegramTransportMode Mode { get; }

        public string WebhookUrl { get; }

        public string WebhookSecretToken { get; }

        public static bool TryFromChannel(string channelId, ChannelSettings settings, out TelegramChannelOptions options)
        {
            options = null;

            if (settings == null
                || !Enum.TryParse<TelegramTransportMode>(settings.Mode, ignoreCase: true, out var mode))
            {
                return false;
            }

            settings.Settings.TryGetValue(BotTokenKey, out var botToken);
            settings.Settings.TryGetValue(ChatIdKey, out var chatId);

            if (string.IsNullOrWhiteSpace(botToken) || string.IsNullOrWhiteSpace(chatId))
            {
                return false;
            }

            settings.Settings.TryGetValue(WebhookUrlKey, out var webhookUrl);
            settings.Settings.TryGetValue(WebhookSecretTokenKey, out var webhookSecretToken);

            // Webhook mode cannot operate without both an inbound URL (to register with Telegram)
            // and a secret token (the only authenticator on the public endpoint). Reject an
            // incomplete webhook channel here, mirroring the BotToken/ChatId required-pair check.
            if (mode == TelegramTransportMode.Webhook
                && (string.IsNullOrWhiteSpace(webhookUrl) || string.IsNullOrWhiteSpace(webhookSecretToken)))
            {
                return false;
            }

            options = new TelegramChannelOptions(
                channelId, botToken, chatId, mode, webhookUrl, webhookSecretToken);
            return true;
        }
    }
}
