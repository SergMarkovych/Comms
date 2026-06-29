using Comms.Types.Configurations;

namespace Comms.App.Channels.Telegram
{
    public sealed class TelegramChannelOptions
    {
        public const string BotTokenKey = "BotToken";
        public const string ChatIdKey = "ChatId";
        public const string WebhookUrlKey = "WebhookUrl";
        public const string WebhookSecretTokenKey = "WebhookSecretToken";
        public const string SupportsTopicsKey = "SupportsTopics";

        public TelegramChannelOptions(
            string channelId,
            string botToken,
            string chatId,
            TelegramTransportMode mode = TelegramTransportMode.LongPoll,
            string webhookUrl = null,
            string webhookSecretToken = null,
            bool supportsTopics = true)
        {
            ChannelId = channelId;
            BotToken = botToken;
            ChatId = chatId;
            Mode = mode;
            WebhookUrl = webhookUrl;
            WebhookSecretToken = webhookSecretToken;
            SupportsTopics = supportsTopics;
        }

        public string ChannelId { get; }

        public string BotToken { get; }

        public string ChatId { get; }

        public TelegramTransportMode Mode { get; }

        public string WebhookUrl { get; }

        public string WebhookSecretToken { get; }

        // Whether this channel's chat supports forum topics. Supergroups do; a DM (one-bot-per-project)
        // does not, so a DM channel sets SupportsTopics=false and topic create/close no-op. Default true
        // preserves existing behavior for channels that don't set the key.
        public bool SupportsTopics { get; }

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

            // Default true: a channel that doesn't set the key keeps topic support (supergroup). Only an
            // explicit "false" (a DM channel) disables it.
            settings.Settings.TryGetValue(SupportsTopicsKey, out var supportsTopicsRaw);
            var supportsTopics = !bool.TryParse(supportsTopicsRaw, out var parsedSupportsTopics) || parsedSupportsTopics;

            // Webhook mode cannot operate without both an inbound URL (to register with Telegram)
            // and a secret token (the only authenticator on the public endpoint). Reject an
            // incomplete webhook channel here, mirroring the BotToken/ChatId required-pair check.
            if (mode == TelegramTransportMode.Webhook
                && (string.IsNullOrWhiteSpace(webhookUrl) || string.IsNullOrWhiteSpace(webhookSecretToken)))
            {
                return false;
            }

            options = new TelegramChannelOptions(
                channelId, botToken, chatId, mode, webhookUrl, webhookSecretToken, supportsTopics);
            return true;
        }
    }
}
