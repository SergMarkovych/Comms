using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Comms.Helper
{
    public static class CommsClientServiceCollectionExtensions
    {
        public static IServiceCollection AddCommsClient(
            this IServiceCollection services,
            IConfiguration configuration)
        {
            services.AddOptions<CommsClientOptions>()
                .Bind(configuration.GetSection(CommsClientOptions.SectionName))
                .ValidateOnStart();

            services.AddHttpClient<ICommsClient, CommsClient>((provider, client) =>
            {
                var options = provider.GetRequiredService<IOptions<CommsClientOptions>>().Value;
                client.BaseAddress = new Uri(options.BaseAddress, UriKind.Absolute);
            });

            return services;
        }
    }
}
