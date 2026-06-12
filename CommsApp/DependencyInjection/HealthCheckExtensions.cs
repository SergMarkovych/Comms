using Comms.App.Data.Requests;
using Comms.Types.Configurations;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Comms.App.DependencyInjection;

public static partial class ServicesExtensions
{
    public static IHealthChecksBuilder AddCommsHealthChecks(this IServiceCollection services, IConfiguration configuration)
    {
        var store = configuration
            .GetSection(CommsSettings.SectionName)
            .GetValue<StoreKind>(nameof(CommsSettings.Store));

        var builder = services
            .AddHealthChecks()
            .AddCheck("self", () => HealthCheckResult.Healthy(), tags: ["live"]);

        // The PendingRequestContext is only registered for the durable (Sqlite/Shared) stores
        // (StoreServicesExtensions.AddPendingRequestStore); AddDbContextCheck on an unregistered
        // context would always report Unhealthy, so InMemory gets a trivial always-reachable check.
        if (store == StoreKind.InMemory)
        {
            return builder.AddCheck("pending-store", () => HealthCheckResult.Healthy(), tags: ["ready"]);
        }

        return builder.AddDbContextCheck<PendingRequestContext>("pending-store", tags: ["ready"]);
    }
}
