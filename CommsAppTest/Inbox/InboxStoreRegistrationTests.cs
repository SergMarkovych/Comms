using Comms.App.Abstractions;
using Comms.App.Data.Inbox;
using Comms.App.DependencyInjection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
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
                "Store=InMemory must resolve the in-memory inbox store.");
        }

        private static ServiceProvider BuildProvider(Dictionary<string, string?> settings)
        {
            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(settings)
                .Build();

            var services = new ServiceCollection();
            services.AddSingleton<TimeProvider>(TimeProvider.System);
            services.AddInboxStore(configuration);

            return services.BuildServiceProvider(new ServiceProviderOptions
            {
                ValidateOnBuild = true,
                ValidateScopes = true,
            });
        }
    }
}
