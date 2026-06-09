using Comms.App.Abstractions;
using Comms.App.Data.Inbox;
using Comms.Types.Configurations;
using Microsoft.EntityFrameworkCore;

namespace Comms.App.DependencyInjection;

public static partial class ServicesExtensions
{
    // Registers the AB#363 inbound transport through its interface, config-driven by CommsSettings.Store
    // exactly like AddPendingRequestStore. Both impls are singletons: the cursor sequence and the
    // new-message signal must be shared across requests (same lifetime rationale as the pending store).
    //
    // Because CommsSettings.Store defaults to Sqlite, the inbox now defaults to the DURABLE store; the
    // InMemory transport stays reachable via Store=InMemory. The durable store consumes an
    // IDbContextFactory (not a scoped DbContext) so the singleton has no captive-scope dependency.
    public static void AddInboxStore(this IServiceCollection services, IConfiguration configuration)
    {
        var store = configuration
            .GetSection(CommsSettings.SectionName)
            .GetValue<StoreKind>(nameof(CommsSettings.Store));

        if (store == StoreKind.InMemory)
        {
            services.AddSingleton<IInboxStore, InMemoryInboxStore>();
            return;
        }

        // Sqlite and Shared both persist durably; a dedicated shared-broker store is not part of this
        // task's scope, so Shared falls back to the durable Sqlite store.
        var connectionString = configuration.GetConnectionString("CommsInbox");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            connectionString = "Data Source=comms-inbox.db";
        }

        services.AddDbContextFactory<InboxContext>(options => options.UseSqlite(connectionString));
        services.AddSingleton<IInboxStore, SqliteInboxStore>();
    }
}
