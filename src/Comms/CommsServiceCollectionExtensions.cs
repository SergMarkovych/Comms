using Comms.Abstractions;
using Comms.Configuration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Comms;

public static class CommsServiceCollectionExtensions
{
    public static IServiceCollection AddComms(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        if (services is null)
        {
            throw new ArgumentNullException(nameof(services));
        }

        if (configuration is null)
        {
            throw new ArgumentNullException(nameof(configuration));
        }

        services.AddOptions<CommsOptions>()
            .Bind(configuration.GetSection(CommsOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddSingleton<IValidateOptions<CommsOptions>, CommsOptionsValidator>();

        services.AddSingleton<IChannelFactory, ChannelFactory>();

        services.AddSingleton<ICorrelationTokenService, CorrelationTokenService>();

        return services;
    }
}
