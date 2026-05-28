using Comms.App.Engine;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Comms.App.DependencyInjection;

public static partial class ServicesExtensions
{
    public static void AddApprovalEngine(this IServiceCollection services)
    {
        // The sweeper resolves TCS waiters held on the concrete engine, so both the interface
        // and the hosted service must point at the same singleton instance.
        services.TryAddSingleton<ApprovalEngine>();
        services.TryAddSingleton<IApprovalEngine>(sp => sp.GetRequiredService<ApprovalEngine>());

        services.AddHostedService<TimeoutSweeper>();
    }
}
