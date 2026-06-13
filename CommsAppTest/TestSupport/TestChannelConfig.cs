namespace Comms.Tests.TestSupport
{
    internal static class TestChannelConfig
    {
        public const string ChannelId = "test";

        // A complete Webhook channel: Mode plus BotToken, ChatId, WebhookUrl and WebhookSecretToken are
        // the full set TelegramChannelOptions.TryFromChannel requires. The WAF host now fails to build
        // when the DefaultChannel is incomplete (AB#522), so these env vars give the "test" channel a
        // shape the real AddTelegramChannels registers, mirroring a tracked production channel.
        public static void SetValidWebhookDefaultChannel()
        {
            Environment.SetEnvironmentVariable("Comms__DefaultChannel", ChannelId);
            Environment.SetEnvironmentVariable("Comms__Channels__test__Mode", "Webhook");
            Environment.SetEnvironmentVariable(
                "Comms__Channels__test__Settings__BotToken", "123456:TEST-BOT-TOKEN");
            Environment.SetEnvironmentVariable("Comms__Channels__test__Settings__ChatId", "555");
            Environment.SetEnvironmentVariable(
                "Comms__Channels__test__Settings__WebhookUrl", "https://example.invalid/webhook");
            Environment.SetEnvironmentVariable(
                "Comms__Channels__test__Settings__WebhookSecretToken", "test-webhook-secret-token");
        }

        // appsettings.Production.json ships a "telegram" Webhook channel with empty Settings — the
        // tracked placeholder whose secrets are injected at deploy (Bicep telegramChatId/telegramWebhookUrl
        // plus the bot token from Key Vault). A WAF host run under the Production environment loads that
        // file, so the all-channel CommsSettingsValidator (AB#522) now rejects the placeholder. Supply the
        // missing Settings here so every channel the test host sees is registerable, mirroring deploy-time
        // injection rather than weakening the validator.
        public static void CompleteProductionTelegramChannel()
        {
            Environment.SetEnvironmentVariable(
                "Comms__Channels__telegram__Settings__BotToken", "123456:PROD-PLACEHOLDER-BOT-TOKEN");
            Environment.SetEnvironmentVariable("Comms__Channels__telegram__Settings__ChatId", "555");
            Environment.SetEnvironmentVariable(
                "Comms__Channels__telegram__Settings__WebhookUrl", "https://example.invalid/webhook");
            Environment.SetEnvironmentVariable(
                "Comms__Channels__telegram__Settings__WebhookSecretToken", "prod-placeholder-webhook-secret");
        }

        public static void Clear()
        {
            Environment.SetEnvironmentVariable("Comms__DefaultChannel", null);
            Environment.SetEnvironmentVariable("Comms__Channels__test__Mode", null);
            Environment.SetEnvironmentVariable("Comms__Channels__test__Settings__BotToken", null);
            Environment.SetEnvironmentVariable("Comms__Channels__test__Settings__ChatId", null);
            Environment.SetEnvironmentVariable("Comms__Channels__test__Settings__WebhookUrl", null);
            Environment.SetEnvironmentVariable("Comms__Channels__test__Settings__WebhookSecretToken", null);
            Environment.SetEnvironmentVariable("Comms__Channels__telegram__Settings__BotToken", null);
            Environment.SetEnvironmentVariable("Comms__Channels__telegram__Settings__ChatId", null);
            Environment.SetEnvironmentVariable("Comms__Channels__telegram__Settings__WebhookUrl", null);
            Environment.SetEnvironmentVariable("Comms__Channels__telegram__Settings__WebhookSecretToken", null);
        }
    }
}
