using Comms.Types.Configurations;

namespace Comms.App.DependencyInjection;

public static partial class ServicesExtensions
{
    public static void AddConfigurations(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<CommsSettings>(configuration.GetSection("CommsSettings"));
    }
}
