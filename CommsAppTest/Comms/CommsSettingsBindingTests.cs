using Comms.App.DependencyInjection;
using Comms.Types.Configurations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Comms.Tests.Comms
{
    [TestClass]
    public class CommsSettingsBindingTests
    {
        private static IConfiguration BuildConfig(Dictionary<string, string> values) =>
            new ConfigurationBuilder().AddInMemoryCollection(values).Build();

        [TestMethod]
        public void ValidConfig_BindsCommsSettings_WithExpectedValues()
        {
            // Both channels are registerable (LongPoll with BotToken+ChatId) so the all-channel
            // CommsSettingsValidator passes (AB#522); the "telegram" channel is the binding-assertion
            // subject and carries an extra free-form Settings key ("Topic") to prove arbitrary-key
            // binding. This test verifies binding mechanics, not channel registration.
            var config = BuildConfig(new Dictionary<string, string>
            {
                ["Comms:DefaultChannel"] = "primary",
                ["Comms:SigningKey"] = "secret",
                ["Comms:InboundOwner"] = "SharedService",
                ["Comms:Store"] = "InMemory",
                ["Comms:Channels:primary:Mode"] = "LongPoll",
                ["Comms:Channels:primary:Settings:BotToken"] = "123:ABC",
                ["Comms:Channels:primary:Settings:ChatId"] = "555",
                ["Comms:Channels:telegram:Mode"] = "LongPoll",
                ["Comms:Channels:telegram:Settings:BotToken"] = "789:XYZ",
                ["Comms:Channels:telegram:Settings:ChatId"] = "777",
                ["Comms:Channels:telegram:Settings:Topic"] = "abc",
                ["Comms:Requests:DefaultTimeout"] = "00:10:00",
                ["Comms:Requests:DefaultOnTimeout"] = "Approve",
                ["Comms:Requests:Policies:risky:Timeout"] = "00:00:30",
                ["Comms:Requests:Policies:risky:OnTimeout"] = "Reject",
            });

            var services = new ServiceCollection();
            services.AddSingleton<IConfiguration>(config);
            services.AddConfigurations(config);
            var provider = services.BuildServiceProvider();

            var options = provider.GetRequiredService<IOptions<CommsSettings>>().Value;

            Assert.AreEqual("primary", options.DefaultChannel, "DefaultChannel should bind.");
            Assert.AreEqual(InboundOwner.SharedService, options.InboundOwner, "InboundOwner enum should bind.");
            Assert.AreEqual(StoreKind.InMemory, options.Store, "Store enum should bind.");
            Assert.IsTrue(options.Channels.ContainsKey("telegram"), "telegram channel should bind.");
            Assert.AreEqual("LongPoll", options.Channels["telegram"].Mode, "Channel mode should bind.");
            Assert.AreEqual("abc", options.Channels["telegram"].Settings["Topic"], "Channel setting should bind.");
            Assert.AreEqual(TimeSpan.FromMinutes(10), options.Requests.DefaultTimeout, "DefaultTimeout should bind.");
            Assert.AreEqual(OnTimeout.Approve, options.Requests.DefaultOnTimeout, "DefaultOnTimeout should bind.");
            Assert.IsTrue(options.Requests.Policies.ContainsKey("risky"), "risky policy should bind.");
            Assert.AreEqual(TimeSpan.FromSeconds(30), options.Requests.Policies["risky"].Timeout, "Policy timeout should bind.");
            Assert.AreEqual(OnTimeout.Reject, options.Requests.Policies["risky"].OnTimeout, "Policy on-timeout should bind.");
        }

        [TestMethod]
        public void DefaultsApply_WhenOptionalFieldsOmitted()
        {
            // DefaultChannel points at a registerable LongPoll channel so CommsSettingsValidator passes;
            // this test asserts default-value binding for the optional fields, not channel registration.
            var config = BuildConfig(new Dictionary<string, string>
            {
                ["Comms:DefaultChannel"] = "primary",
                ["Comms:SigningKey"] = "secret",
                ["Comms:Channels:primary:Mode"] = "LongPoll",
                ["Comms:Channels:primary:Settings:BotToken"] = "123:ABC",
                ["Comms:Channels:primary:Settings:ChatId"] = "555",
            });

            var services = new ServiceCollection();
            services.AddSingleton<IConfiguration>(config);
            services.AddConfigurations(config);
            var provider = services.BuildServiceProvider();

            var options = provider.GetRequiredService<IOptions<CommsSettings>>().Value;

            Assert.AreEqual(InboundOwner.InProcess, options.InboundOwner, "InboundOwner should default to InProcess.");
            Assert.AreEqual(StoreKind.Sqlite, options.Store, "Store should default to Sqlite.");
            Assert.AreEqual(OnTimeout.Reject, options.Requests.DefaultOnTimeout, "DefaultOnTimeout should default to Reject.");
            Assert.AreEqual(TimeSpan.FromMinutes(5), options.Requests.DefaultTimeout, "DefaultTimeout should default to 5 min.");
        }
    }
}
