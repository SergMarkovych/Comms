using Comms.App.Business.Comms;

namespace Comms.App.DependencyInjection;

public static partial class ServicesExtensions
{
    public static void AddCommsFacade(this IServiceCollection services)
    {
        services.AddScoped<ICommsFacade, CommsFacade>();
    }
}
