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
            var config = BuildConfig(new Dictionary<string, string>
            {
                ["Comms:DefaultChannel"] = "telegram",
                ["Comms:SigningKey"] = "secret",
                ["Comms:InboundOwner"] = "SharedService",
                ["Comms:Store"] = "InMemory",
                ["Comms:Channels:telegram:Mode"] = "Bot",
                ["Comms:Channels:telegram:Settings:Token"] = "abc",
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

            Assert.AreEqual("telegram", options.DefaultChannel, "DefaultChannel should bind.");
            Assert.AreEqual(InboundOwner.SharedService, options.InboundOwner, "InboundOwner enum should bind.");
            Assert.AreEqual(StoreKind.InMemory, options.Store, "Store enum should bind.");
            Assert.IsTrue(options.Channels.ContainsKey("telegram"), "telegram channel should bind.");
            Assert.AreEqual("Bot", options.Channels["telegram"].Mode, "Channel mode should bind.");
            Assert.AreEqual("abc", options.Channels["telegram"].Settings["Token"], "Channel setting should bind.");
            Assert.AreEqual(TimeSpan.FromMinutes(10), options.Requests.DefaultTimeout, "DefaultTimeout should bind.");
            Assert.AreEqual(OnTimeout.Approve, options.Requests.DefaultOnTimeout, "DefaultOnTimeout should bind.");
            Assert.IsTrue(options.Requests.Policies.ContainsKey("risky"), "risky policy should bind.");
            Assert.AreEqual(TimeSpan.FromSeconds(30), options.Requests.Policies["risky"].Timeout, "Policy timeout should bind.");
            Assert.AreEqual(OnTimeout.Reject, options.Requests.Policies["risky"].OnTimeout, "Policy on-timeout should bind.");
        }

        [TestMethod]
        public void DefaultsApply_WhenOptionalFieldsOmitted()
        {
            var config = BuildConfig(new Dictionary<string, string>
            {
                ["Comms:DefaultChannel"] = "telegram",
                ["Comms:SigningKey"] = "secret",
                ["Comms:Channels:telegram:Mode"] = "Bot",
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
