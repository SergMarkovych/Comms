using Comms.App.DependencyInjection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Comms.Tests.Comms
{
    [TestClass]
    public class CommsSettingsValidationTests
    {
        private static async Task<OptionsValidationException> StartAndCaptureFailureAsync(
            Dictionary<string, string> values)
        {
            var config = new ConfigurationBuilder().AddInMemoryCollection(values).Build();

            using var host = Host.CreateDefaultBuilder()
                .ConfigureServices(services =>
                {
                    services.AddSingleton<IConfiguration>(config);
                    services.AddConfigurations(config);
                })
                .Build();

            return await Assert.ThrowsExactlyAsync<OptionsValidationException>(
                async () => await host.StartAsync().ConfigureAwait(false)).ConfigureAwait(false);
        }

        [TestMethod]
        public async Task MissingDefaultChannel_FailsOnStart_AndNamesField()
        {
            var ex = await StartAndCaptureFailureAsync(new Dictionary<string, string>
            {
                ["Comms:SigningKey"] = "secret",
                ["Comms:Channels:telegram:Mode"] = "Bot",
            }).ConfigureAwait(false);

            StringAssert.Contains(ex.Message, "DefaultChannel",
                $"Validation failure should name DefaultChannel; got '{ex.Message}'.");
        }

        [TestMethod]
        public async Task DefaultChannelNotInChannels_FailsCrossFieldValidation()
        {
            var ex = await StartAndCaptureFailureAsync(new Dictionary<string, string>
            {
                ["Comms:DefaultChannel"] = "slack",
                ["Comms:SigningKey"] = "secret",
                ["Comms:Channels:telegram:Mode"] = "Bot",
            }).ConfigureAwait(false);

            StringAssert.Contains(ex.Message, "slack",
                $"Cross-field failure should name the missing channel; got '{ex.Message}'.");
            StringAssert.Contains(ex.Message, "Channels",
                $"Cross-field failure should reference Channels; got '{ex.Message}'.");
        }

        [TestMethod]
        public async Task IncompleteDefaultChannel_FailsOnStart_AndNamesChannel()
        {
            // The DefaultChannel exists by key but its Webhook settings are incomplete (no BotToken/ChatId/
            // WebhookUrl/WebhookSecretToken), so AddTelegramChannels would skip it and leave the unkeyed
            // IForumTopicService alias dangling -> HTTP 500 per request. Validation must crash the host at
            // start instead, naming the channel (AB#522).
            var ex = await StartAndCaptureFailureAsync(new Dictionary<string, string>
            {
                ["Comms:DefaultChannel"] = "test",
                ["Comms:SigningKey"] = "secret",
                ["Comms:Channels:test:Mode"] = "Webhook",
            }).ConfigureAwait(false);

            StringAssert.Contains(ex.Message, "test",
                $"The fail-fast must name the unregisterable DefaultChannel; got '{ex.Message}'.");
            StringAssert.Contains(ex.Message, "cannot be registered",
                $"The failure must explain the channel cannot be registered; got '{ex.Message}'.");
        }

        [TestMethod]
        public async Task CompleteWebhookDefaultChannel_StartsWithoutFailure()
        {
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string>
            {
                ["Comms:DefaultChannel"] = "test",
                ["Comms:SigningKey"] = "secret",
                ["Comms:Channels:test:Mode"] = "Webhook",
                ["Comms:Channels:test:Settings:BotToken"] = "123:ABC",
                ["Comms:Channels:test:Settings:ChatId"] = "555",
                ["Comms:Channels:test:Settings:WebhookUrl"] = "https://example.invalid/webhook",
                ["Comms:Channels:test:Settings:WebhookSecretToken"] = "secret-token",
            }).Build();

            using var host = Host.CreateDefaultBuilder()
                .ConfigureServices(services =>
                {
                    services.AddSingleton<IConfiguration>(config);
                    services.AddConfigurations(config);
                })
                .Build();

            await host.StartAsync().ConfigureAwait(false);
            await host.StopAsync().ConfigureAwait(false);
        }

        [TestMethod]
        public async Task IncompleteNonDefaultChannel_FailsOnStart_AndNamesChannel()
        {
            // DefaultChannel "primary" is a complete LongPoll channel, but the non-default "secondary"
            // channel is missing BotToken/ChatId so AddTelegramChannels would skip it and it would
            // silently never deliver. Fail-loud consistency (AB#522): any unregisterable configured
            // channel must crash the host at start, not just the DefaultChannel.
            var ex = await StartAndCaptureFailureAsync(new Dictionary<string, string>
            {
                ["Comms:DefaultChannel"] = "primary",
                ["Comms:SigningKey"] = "secret",
                ["Comms:Channels:primary:Mode"] = "LongPoll",
                ["Comms:Channels:primary:Settings:BotToken"] = "123:ABC",
                ["Comms:Channels:primary:Settings:ChatId"] = "555",
                ["Comms:Channels:secondary:Mode"] = "LongPoll",
            }).ConfigureAwait(false);

            StringAssert.Contains(ex.Message, "secondary",
                $"The fail-fast must name the unregisterable non-default channel; got '{ex.Message}'.");
            StringAssert.Contains(ex.Message, "cannot be registered",
                $"The failure must explain the channel cannot be registered; got '{ex.Message}'.");
        }

        [TestMethod]
        public async Task MissingSigningKey_FailsOnStart_AndNamesField()
        {
            var ex = await StartAndCaptureFailureAsync(new Dictionary<string, string>
            {
                ["Comms:DefaultChannel"] = "telegram",
                ["Comms:Channels:telegram:Mode"] = "Bot",
            }).ConfigureAwait(false);

            StringAssert.Contains(ex.Message, "SigningKey",
                $"Validation failure should name SigningKey; got '{ex.Message}'.");
        }
    }
}
