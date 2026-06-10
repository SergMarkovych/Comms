using System.Collections.Generic;
using Comms.App.Abstractions;
using Comms.App.Channels.Telegram;
using Comms.App.DependencyInjection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Comms.Tests.Channels.Telegram
{
    // The real AddTelegramChannels DI path the API tests bypass (CommsTestHost registers a FAKE
    // IForumTopicService). CommsController takes an UNKEYED IForumTopicService, but the service is
    // registered keyed-per-channel; the unkeyed binding is derived from DefaultChannel. This asserts
    // that the controller's dependency actually resolves — the failure class behind the prior DI
    // constructor bug this codebase hit. (Whole-graph ValidateOnBuild is the real host's job over the
    // full composition; in isolation AddTelegramChannels pulls in IApprovalEngine et al., so this
    // targets the topic-service binding directly rather than re-composing the whole app.)
    [TestClass]
    public class ForumTopicServiceRegistrationTests
    {
        [TestMethod]
        public void DefaultTelegramChannel_Resolves_UnkeyedForumTopicService()
        {
            using var provider = BuildProvider(new Dictionary<string, string?>
            {
                ["Comms:DefaultChannel"] = "telegram",
                ["Comms:SigningKey"] = "secret",
                ["Comms:Channels:telegram:Mode"] = "LongPoll",
                ["Comms:Channels:telegram:Settings:BotToken"] = "123:ABC",
                ["Comms:Channels:telegram:Settings:ChatId"] = "555",
            });

            var service = provider.GetRequiredService<IForumTopicService>();

            Assert.IsInstanceOfType<TelegramForumTopicService>(
                service,
                "The unkeyed IForumTopicService (CommsController's constructor dependency) must resolve to the DefaultChannel's Telegram forum-topic service.");
        }

        private static ServiceProvider BuildProvider(Dictionary<string, string?> settings)
        {
            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(settings)
                .Build();

            var services = new ServiceCollection();
            services.AddLogging();
            services.AddSingleton<TimeProvider>(TimeProvider.System);
            services.AddTelegramChannels(configuration);

            return services.BuildServiceProvider(new ServiceProviderOptions
            {
                ValidateScopes = true,
            });
        }
    }
}
