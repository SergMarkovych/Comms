using Comms.App.Abstractions;
using Comms.App.Data.Inbox;
using Comms.App.DependencyInjection;
using Comms.Tests.TestSupport;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Comms.Tests.Inbox
{
    // The inbox transport is config-only, like the pending store: Store=InMemory keeps the in-memory
    // transport; any durable StoreKind resolves the SQLite store. These assert the DI graph actually
    // builds (ValidateOnBuild) and resolves the right impl — the wiring the store unit tests bypass by
    // constructing the store directly.
    [TestClass]
    public class InboxStoreRegistrationTests
    {
        [TestMethod]
        public void DurableStore_Resolves_SqliteInboxStore()
        {
            using var provider = BuildProvider(new Dictionary<string, string?>
            {
                ["Comms:Store"] = "Sqlite",
                ["ConnectionStrings:CommsInbox"] = "Data Source=:memory:",
            });

            var store = provider.GetRequiredService<IInboxStore>();

            Assert.IsInstanceOfType<SqliteInboxStore>(
                store,
                "Store=Sqlite must resolve the durable SQLite inbox store.");
        }

        [TestMethod]
        public void InMemoryStore_Resolves_InMemoryInboxStore()
        {
            using var provider = BuildProvider(new Dictionary<string, string?>
            {
                ["Comms:Store"] = "InMemory",
            });

            var store = provider.GetRequiredService<IInboxStore>();

            Assert.IsInstanceOfType<InMemoryInboxStore>(
                store,
                "Store=InMemory must resolve the in-memory inbox store in Development.");
        }

        [TestMethod]
        public void DurableStore_InProduction_Resolves_SqliteInboxStore()
        {
            using var provider = BuildProvider(
                new Dictionary<string, string?>
                {
                    ["Comms:Store"] = "Sqlite",
                    ["ConnectionStrings:CommsInbox"] = "Data Source=:memory:",
                },
                new TestHostEnvironment(Environments.Production));

            var store = provider.GetRequiredService<IInboxStore>();

            Assert.IsInstanceOfType<SqliteInboxStore>(
                store,
                "The durable store must stay registrable outside Development.");
        }

        // AB#841: the in-memory inbox drops unacked messages and resets its sequence on restart, so a
        // consumer holding a higher cursor silently misses messages. Outside Development that must
        // crash startup instead of running lossy.
        [TestMethod]
        [DataRow("Production")]
        [DataRow("Staging")]
        [DataRow("Test")]
        public void InMemoryStore_OutsideDevelopment_FailsStartup(string environmentName)
        {
            var ex = Assert.ThrowsExactly<InvalidOperationException>(() => BuildProvider(
                new Dictionary<string, string?> { ["Comms:Store"] = "InMemory" },
                new TestHostEnvironment(environmentName)));

            StringAssert.Contains(ex.Message, "Comms:Store", "The error must name the setting to fix.");
            StringAssert.Contains(ex.Message, "InMemory", "The error must name the rejected store.");
            StringAssert.Contains(ex.Message, environmentName, "The error must name the environment.");
        }

        // A missing Comms:Store key binds to StoreKind's zero value (InMemory) in the registration, so
        // it must be just as loud as an explicit InMemory outside Development — never silently lossy.
        [TestMethod]
        public void MissingStoreKey_OutsideDevelopment_FailsStartup()
        {
            var ex = Assert.ThrowsExactly<InvalidOperationException>(() => BuildProvider(
                [],
                new TestHostEnvironment(Environments.Production)));

            StringAssert.Contains(ex.Message, "InMemory", "The error must name the effective store.");
        }

        private static ServiceProvider BuildProvider(
            Dictionary<string, string?> settings,
            IHostEnvironment environment = null)
        {
            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(settings)
                .Build();

            var services = new ServiceCollection();
            services.AddSingleton<TimeProvider>(TimeProvider.System);
            services.AddInboxStore(configuration, environment ?? TestHostEnvironment.Development);

            return services.BuildServiceProvider(new ServiceProviderOptions
            {
                ValidateOnBuild = true,
                ValidateScopes = true,
            });
        }
    }
}
