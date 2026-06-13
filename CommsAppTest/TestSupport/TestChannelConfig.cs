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

        public static void Clear()
        {
            Environment.SetEnvironmentVariable("Comms__DefaultChannel", null);
            Environment.SetEnvironmentVariable("Comms__Channels__test__Mode", null);
            Environment.SetEnvironmentVariable("Comms__Channels__test__Settings__BotToken", null);
            Environment.SetEnvironmentVariable("Comms__Channels__test__Settings__ChatId", null);
            Environment.SetEnvironmentVariable("Comms__Channels__test__Settings__WebhookUrl", null);
            Environment.SetEnvironmentVariable("Comms__Channels__test__Settings__WebhookSecretToken", null);
        }
    }
}
