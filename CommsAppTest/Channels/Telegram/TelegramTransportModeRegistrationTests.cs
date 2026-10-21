using Comms.App.Abstractions;
using Comms.App.Channels.Telegram;
using Comms.App.DependencyInjection;
using Comms.App.Engine;
using Comms.Models;
using Comms.Tests.TestSupport;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Comms.Tests.Channels.Telegram
{
    // AC: switching webhook <-> long-poll is config-only. These tests assert that the SAME wiring
    // code, fed only different config, registers the matching inbound consumer and never the other.
    [TestClass]
    public class TelegramTransportModeRegistrationTests
    {
        [TestMethod]
        public void WebhookMode_RegistersWebhookRegistrar_AndNoLongPollReceiver()
        {
            var services = BuildChannels(new Dictionary<string, string>
            {
                ["Comms:DefaultChannel"] = "telegram",
                ["Comms:SigningKey"] = "secret",
                ["Comms:Channels:telegram:Mode"] = "Webhook",
                ["Comms:Channels:telegram:Settings:BotToken"] = "123456:ABC-DEF1234ghIkl-zyx57W2v1u123ew11",
                ["Comms:Channels:telegram:Settings:ChatId"] = "1",
                ["Comms:Channels:telegram:Settings:WebhookUrl"] = "https://example.test/webhook/telegram/telegram",
                ["Comms:Channels:telegram:Settings:WebhookSecretToken"] = "s3cr3t",
            });

            var hosted = ResolveHostedServices(services);

            Assert.IsTrue(hosted.OfType<TelegramWebhookRegistrar>().Any(),
                "Webhook mode must register the webhook registrar.");
            Assert.IsFalse(hosted.OfType<TelegramInboundReceiver>().Any(),
                "Webhook mode must NOT start a long-poll receiver.");
        }

        [TestMethod]
        public void LongPollMode_RegistersLongPollReceiver_AndNoWebhookRegistrar()
        {
            var services = BuildChannels(new Dictionary<string, string>
            {
                ["Comms:DefaultChannel"] = "telegram",
                ["Comms:SigningKey"] = "secret",
                ["Comms:Channels:telegram:Mode"] = "LongPoll",
                ["Comms:Channels:telegram:Settings:BotToken"] = "123456:ABC-DEF1234ghIkl-zyx57W2v1u123ew11",
                ["Comms:Channels:telegram:Settings:ChatId"] = "1",
            });

            var hosted = ResolveHostedServices(services);

            Assert.IsTrue(hosted.OfType<TelegramInboundReceiver>().Any(),
                "Long-poll mode must register the long-poll receiver.");
            Assert.IsFalse(hosted.OfType<TelegramWebhookRegistrar>().Any(),
                "Long-poll mode must NOT register the webhook registrar.");
        }

        [TestMethod]
        public void SwitchingModeOnSameChannel_IsConfigOnly_FlipsTheRegisteredConsumer()
        {
            var longPoll = ResolveHostedServices(BuildChannels(new Dictionary<string, string>
            {
                ["Comms:DefaultChannel"] = "telegram",
                ["Comms:SigningKey"] = "secret",
                ["Comms:Channels:telegram:Mode"] = "LongPoll",
                ["Comms:Channels:telegram:Settings:BotToken"] = "123456:ABC-DEF1234ghIkl-zyx57W2v1u123ew11",
                ["Comms:Channels:telegram:Settings:ChatId"] = "1",
            }));

            var webhook = ResolveHostedServices(BuildChannels(new Dictionary<string, string>
            {
                ["Comms:DefaultChannel"] = "telegram",
                ["Comms:SigningKey"] = "secret",
                ["Comms:Channels:telegram:Mode"] = "Webhook",
                ["Comms:Channels:telegram:Settings:BotToken"] = "123456:ABC-DEF1234ghIkl-zyx57W2v1u123ew11",
                ["Comms:Channels:telegram:Settings:ChatId"] = "1",
                ["Comms:Channels:telegram:Settings:WebhookUrl"] = "https://example.test/webhook/telegram/telegram",
                ["Comms:Channels:telegram:Settings:WebhookSecretToken"] = "s3cr3t",
            }));

            Assert.IsTrue(longPoll.OfType<TelegramInboundReceiver>().Any() && !longPoll.OfType<TelegramWebhookRegistrar>().Any(),
                "LongPoll config must yield only the long-poll receiver.");
            Assert.IsTrue(webhook.OfType<TelegramWebhookRegistrar>().Any() && !webhook.OfType<TelegramInboundReceiver>().Any(),
                "Webhook config must yield only the webhook registrar.");
        }

        [TestMethod]
        public void IncompleteWebhookChannel_IsDropped_AndWarnsAtStartup()
        {
            // Missing WebhookSecretToken — exactly the prod-config gap that shipped silently (AB#327).
            // The channel must NOT register a consumer, and the drop must be made visible via the warner.
            var services = BuildChannels(new Dictionary<string, string>
            {
                ["Comms:DefaultChannel"] = "telegram",
                ["Comms:SigningKey"] = "secret",
                ["Comms:Channels:telegram:Mode"] = "Webhook",
                ["Comms:Channels:telegram:Settings:BotToken"] = "123456:ABC-DEF1234ghIkl-zyx57W2v1u123ew11",
                ["Comms:Channels:telegram:Settings:ChatId"] = "1",
                ["Comms:Channels:telegram:Settings:WebhookUrl"] = "https://example.test/webhook/telegram/telegram",
                // WebhookSecretToken intentionally omitted.
            });

            var hosted = ResolveHostedServices(services);

            Assert.IsFalse(hosted.OfType<TelegramWebhookRegistrar>().Any(),
                "An incomplete webhook channel must NOT register a webhook registrar.");
            Assert.IsTrue(hosted.OfType<DroppedTelegramChannelWarner>().Any(),
                "A dropped channel must register the startup warner so the failure is visible, not silent.");
        }

        [TestMethod]
        public void CompleteWebhookChannel_RegistersNoDroppedWarner()
        {
            var services = BuildChannels(new Dictionary<string, string>
            {
                ["Comms:DefaultChannel"] = "telegram",
                ["Comms:SigningKey"] = "secret",
                ["Comms:Channels:telegram:Mode"] = "Webhook",
                ["Comms:Channels:telegram:Settings:BotToken"] = "123456:ABC-DEF1234ghIkl-zyx57W2v1u123ew11",
                ["Comms:Channels:telegram:Settings:ChatId"] = "1",
                ["Comms:Channels:telegram:Settings:WebhookUrl"] = "https://example.test/webhook/telegram/telegram",
                ["Comms:Channels:telegram:Settings:WebhookSecretToken"] = "s3cr3t",
            });

            var hosted = ResolveHostedServices(services);

            Assert.IsFalse(hosted.OfType<DroppedTelegramChannelWarner>().Any(),
                "A complete channel must not trigger the dropped-channel warner.");
        }

        private static IServiceCollection BuildChannels(Dictionary<string, string> config)
        {
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(config).Build();

            var services = new ServiceCollection();
            services.AddLogging();

            // The hosted-service factories depend on the engine + token service; provide them so the
            // resolved consumers can be constructed without a real DB or Telegram connection.
            services.AddSingleton<IApprovalEngine, NoopApprovalEngine>();
            services.AddSingleton<ICorrelationTokenService, NoopCorrelationTokenService>();

            // The shared update processor now also enqueues owner messages, so the inbox store must
            // be resolvable when the hosted-service factories construct it.
            services.AddSingleton(TimeProvider.System);
            services.AddInboxStore(configuration, TestHostEnvironment.Development);

            services.AddTelegramChannels(configuration);
            return services;
        }

        private static List<IHostedService> ResolveHostedServices(IServiceCollection services) =>
            services.BuildServiceProvider().GetServices<IHostedService>().ToList();

        private sealed class NoopApprovalEngine : IApprovalEngine
        {
            public Task<bool> CompleteAsync(string token, ApprovalOption selected, CancellationToken ct) =>
                Task.FromResult(true);

            public Task<PendingTicket> CreatePendingAsync(ApprovalRequest request, CancellationToken ct) =>
                throw new NotSupportedException();

            public Task<Answer> AwaitAnswerAsync(Guid requestId, TimeSpan maxWait, CancellationToken ct) =>
                throw new NotSupportedException();
        }

        private sealed class NoopCorrelationTokenService : ICorrelationTokenService
        {
            public string Mint(Guid requestId) => requestId.ToString("N");

            public bool TryVerify(string token, out Guid requestId)
            {
                requestId = Guid.Empty;
                return false;
            }
        }
    }
}
