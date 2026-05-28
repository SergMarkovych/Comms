using Comms.App.Business.Sample;

namespace Comms.App.DependencyInjection;

public static partial class ServicesExtensions
{
    public static void AddFacades(this IServiceCollection services)
    {
        services.AddScoped<ISampleFacade, SampleFacade>();
    }
}
