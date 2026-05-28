using Comms.App.Abstractions;
using Comms.App.Data.Requests;
using Comms.Types.Configurations;
using Microsoft.EntityFrameworkCore;

namespace Comms.App.DependencyInjection;

public static partial class ServicesExtensions
{
    public static void AddPendingRequestStore(this IServiceCollection services, IConfiguration configuration)
    {
        var store = configuration
            .GetSection(CommsSettings.SectionName)
            .GetValue<StoreKind>(nameof(CommsSettings.Store));

        if (store == StoreKind.InMemory)
        {
            services.AddSingleton<IPendingRequestStore, InMemoryPendingRequestStore>();
            return;
        }

        // Sqlite and Shared both persist durably; a dedicated shared-broker store is not part of
        // this task's scope, so Shared falls back to the durable Sqlite store.
        var connectionString = configuration.GetConnectionString("CommsPending");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            connectionString = "Data Source=comms-pending.db";
        }

        services.AddDbContext<PendingRequestContext>(options => options.UseSqlite(connectionString));
        services.AddScoped<IPendingRequestStore, SqlitePendingRequestStore>();
    }
}
