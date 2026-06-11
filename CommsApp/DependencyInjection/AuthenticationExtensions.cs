using Comms.App.Authentication;
using Comms.Types.Configurations;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.Tokens;

namespace Comms.App.DependencyInjection;

public static partial class ServicesExtensions
{
    public static void AddCommsAuthentication(
        this IServiceCollection services,
        IConfiguration configuration,
        IHostEnvironment environment)
    {
        var auth = new AuthSettings();
        configuration.GetSection(AuthSettings.SectionName).Bind(auth);

        var apiKey = configuration["Comms:ApiKey"] ?? string.Empty;
        var isProduction = environment.IsProduction();

        AuthConfigValidator.Validate(auth, apiKey, isProduction);

        var devOpenWhenUnconfigured =
            auth.Mode == AuthMode.ApiKey && apiKey.Length == 0 && !isProduction;

        var schemes = SchemesFor(auth.Mode);
        var defaultScheme = schemes[0];

        var authBuilder = services.AddAuthentication(defaultScheme);

        if (schemes.Contains(ApiKeyAuthenticationHandler.SchemeName))
        {
            authBuilder.AddScheme<ApiKeyAuthenticationSchemeOptions, ApiKeyAuthenticationHandler>(
                ApiKeyAuthenticationHandler.SchemeName,
                options =>
                {
                    options.ConfiguredApiKey = apiKey;
                    options.DevOpenWhenUnconfigured = devOpenWhenUnconfigured;
                });
        }

        if (schemes.Contains(JwtBearerDefaults.AuthenticationScheme))
        {
            authBuilder.AddJwtBearer(JwtBearerDefaults.AuthenticationScheme, options =>
            {
                options.Authority = auth.Entra.Authority;
                options.Audience = auth.Entra.Audience;
                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidateAudience = true,
                    ValidateLifetime = true,
                    ValidIssuer = auth.Entra.Authority,
                    ValidAudience = auth.Entra.Audience,
                };
            });
        }

        services.AddAuthorization(options =>
        {
            options.FallbackPolicy = new AuthorizationPolicyBuilder()
                .AddAuthenticationSchemes(schemes)
                .RequireAuthenticatedUser()
                .Build();
        });

        if (auth.Mode == AuthMode.Both)
        {
            services.AddHostedService<TransitionalAuthModeWarning>();
        }
    }

    private static string[] SchemesFor(AuthMode mode) => mode switch
    {
        AuthMode.ApiKey => [ApiKeyAuthenticationHandler.SchemeName],
        AuthMode.Entra => [JwtBearerDefaults.AuthenticationScheme],
        AuthMode.Both => [ApiKeyAuthenticationHandler.SchemeName, JwtBearerDefaults.AuthenticationScheme],
        _ => throw new InvalidOperationException($"Unhandled auth mode '{mode}'."),
    };
}
