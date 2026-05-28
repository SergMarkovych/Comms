using Comms.App.Configuration;
using Comms.Types.Configurations;
using Microsoft.Extensions.Options;

namespace Comms.App.DependencyInjection;

public static partial class ServicesExtensions
{
    public static void AddConfigurations(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<CommsSettings>()
            .Bind(configuration.GetSection(CommsSettings.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddSingleton<IValidateOptions<CommsSettings>, CommsSettingsValidator>();
    }
}
