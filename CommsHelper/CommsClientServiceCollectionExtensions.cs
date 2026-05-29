using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Comms.Helper
{
    public static class CommsClientServiceCollectionExtensions
    {
        // Must match the header the Comms service's API-key gate reads (CommsApp ApiKeyAuthenticationMiddleware).
        private const string ApiKeyHeader = "X-Comms-Api-Key";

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

                // Attach the opt-in API key as a default header so every request carries it. Skipped when
                // empty (the Comms service then has no key configured). Set once here, never logged.
                if (!string.IsNullOrEmpty(options.ApiKey))
                {
                    client.DefaultRequestHeaders.Add(ApiKeyHeader, options.ApiKey);
                }
            });

            return services;
        }
    }
}
