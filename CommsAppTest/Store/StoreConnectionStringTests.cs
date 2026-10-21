using Comms.App.Data.Inbox;
using Comms.App.Data.Requests;
using Comms.App.DependencyInjection;
using Comms.Tests.TestSupport;
using Comms.Types.Configurations;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Comms.Tests.Store
{
    // AB#517 regression guard: production lost both SQLite databases because the deployment set
    // ConnectionStrings__Default (nothing reads it) while the code reads CommsPending / CommsInbox.
    // These assert the registered DbContext honors the configured key, NOT the CWD-relative fallback.
    [TestClass]
    public class StoreConnectionStringTests
    {
        [TestMethod]
        public void PendingStore_HonorsCommsPendingKey_NotCwdFallback()
        {
            const string sentinel = "Data Source=/tmp/ab517-pending-sentinel.db";

            using var provider = BuildProvider(new Dictionary<string, string?>
            {
                ["Comms:Store"] = "Sqlite",
                ["ConnectionStrings:CommsPending"] = sentinel,
            });

            using var scope = provider.CreateScope();
            var context = scope.ServiceProvider.GetRequiredService<PendingRequestContext>();
            var connectionString = context.Database.GetDbConnection().ConnectionString;

            StringAssert.Contains(
                connectionString,
                "ab517-pending-sentinel.db",
                "Pending store must honor ConnectionStrings:CommsPending, not the comms-pending.db CWD fallback.");
        }

        [TestMethod]
        public void InboxStore_HonorsCommsInboxKey_NotCwdFallback()
        {
            const string sentinel = "Data Source=/tmp/ab517-inbox-sentinel.db";

            using var provider = BuildProvider(new Dictionary<string, string?>
            {
                ["Comms:Store"] = "Sqlite",
                ["ConnectionStrings:CommsInbox"] = sentinel,
            });

            var factory = provider.GetRequiredService<IDbContextFactory<InboxContext>>();
            using var context = factory.CreateDbContext();
            var connectionString = context.Database.GetDbConnection().ConnectionString;

            StringAssert.Contains(
                connectionString,
                "ab517-inbox-sentinel.db",
                "Inbox store must honor ConnectionStrings:CommsInbox, not the comms-inbox.db CWD fallback.");
        }

        private static ServiceProvider BuildProvider(Dictionary<string, string?> settings)
        {
            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(settings)
                .Build();

            var services = new ServiceCollection();
            services.AddSingleton<TimeProvider>(TimeProvider.System);
            services.Configure<CommsSettings>(configuration.GetSection(CommsSettings.SectionName));
            services.AddPendingRequestStore(configuration);
            services.AddInboxStore(configuration, TestHostEnvironment.Development);

            return services.BuildServiceProvider(new ServiceProviderOptions
            {
                ValidateOnBuild = true,
                ValidateScopes = true,
            });
        }
    }
}
