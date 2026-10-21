using Comms.App.Abstractions;
using Comms.App.Data.Inbox;
using Comms.Types.Configurations;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;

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
    //
    // AB#841: the InMemory transport is Development-only. A restart drops every unacked owner message
    // and restarts the sequence at 1, so a consumer still holding a higher cursor silently skips new
    // messages until it restarts too. Outside Development that fails startup instead of running lossy.
    // The check is on the EFFECTIVE value: a missing Comms:Store key reads as StoreKind's zero value
    // (InMemory) here, so it is rejected just like an explicit InMemory.
    public static void AddInboxStore(this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(environment);

        var store = configuration
            .GetSection(CommsSettings.SectionName)
            .GetValue<StoreKind>(nameof(CommsSettings.Store));

        if (store == StoreKind.InMemory)
        {
            if (!environment.IsDevelopment())
            {
                throw new InvalidOperationException(
                    $"Comms:Store resolves to '{StoreKind.InMemory}' in environment '{environment.EnvironmentName}'. "
                    + "The in-memory inbox loses unacknowledged owner messages on restart and resets the inbox "
                    + "sequence, so a consumer holding a later cursor silently misses messages. It is allowed "
                    + $"only in {Environments.Development}; set Comms:Store to '{StoreKind.Sqlite}' (the durable default).");
            }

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
