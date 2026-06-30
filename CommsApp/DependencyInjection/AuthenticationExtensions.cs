using Comms.App.Authentication;
using Comms.Types.Configurations;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.IdentityModel.Tokens;

namespace Comms.App.DependencyInjection;

public static partial class ServicesExtensions
{
    public static void AddCommsAuthentication(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var auth = new AuthSettings();
        configuration.GetSection(AuthSettings.SectionName).Bind(auth);

        var apiKey = configuration["Comms:ApiKey"] ?? string.Empty;

        var channelKeys = BuildChannelKeys(configuration, apiKey);

        AuthConfigValidator.Validate(auth);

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
                    options.ChannelKeys = channelKeys;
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
                    ValidateIssuerSigningKey = true,
                    RequireSignedTokens = true,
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

    public const string ChannelApiKeySettingsKey = "ApiKey";

    // Per-channel API keys (channelId -> key) are supplied like any other channel secret: an "ApiKey"
    // entry in that channel's Settings (env-var injectable, e.g. Comms__Channels__cha__Settings__ApiKey).
    // Empty/whitespace values are skipped so a blank key can never authorize a channel. When no channel
    // defines a key the map is empty and the admin Comms:ApiKey is the sole credential (back-compat).
    private static Dictionary<string, string> BuildChannelKeys(IConfiguration configuration, string adminKey)
    {
        var comms = new CommsSettings();
        configuration.GetSection(CommsSettings.SectionName).Bind(comms);

        return BuildChannelKeys(comms.Channels, adminKey);
    }

    // Fail-loud on key collisions (house rule: safety-critical config must crash startup, not default to
    // an ambiguous identity). A per-channel key that equals the admin key would silently escalate that
    // channel to all-channels access; two channels sharing a key make the authenticated identity
    // nondeterministic (dictionary-iteration order decides which channel wins). Reject both at startup.
    internal static Dictionary<string, string> BuildChannelKeys(
        IReadOnlyDictionary<string, ChannelSettings> channels,
        string adminKey)
    {
        var channelKeys = new Dictionary<string, string>(StringComparer.Ordinal);
        var keyOwner = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var (channelId, channel) in channels)
        {
            if (channel?.Settings == null
                || !channel.Settings.TryGetValue(ChannelApiKeySettingsKey, out var key)
                || string.IsNullOrWhiteSpace(key))
            {
                continue;
            }

            if (!string.IsNullOrWhiteSpace(adminKey) && string.Equals(key, adminKey, StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"Channel '{channelId}' defines an ApiKey equal to the admin Comms:ApiKey. A per-channel "
                    + "key must be distinct from the admin key, otherwise it silently escalates that channel "
                    + "to all-channels access.");
            }

            if (keyOwner.TryGetValue(key, out var firstOwner))
            {
                throw new InvalidOperationException(
                    $"Channels '{firstOwner}' and '{channelId}' define the same ApiKey. Per-channel keys must "
                    + "be unique so an authenticated request maps to exactly one channel.");
            }

            keyOwner[key] = channelId;
            channelKeys[channelId] = key;
        }

        return channelKeys;
    }

    private static string[] SchemesFor(AuthMode mode) => mode switch
    {
        AuthMode.ApiKey => [ApiKeyAuthenticationHandler.SchemeName],
        AuthMode.Entra => [JwtBearerDefaults.AuthenticationScheme],
        AuthMode.Both => [ApiKeyAuthenticationHandler.SchemeName, JwtBearerDefaults.AuthenticationScheme],
        _ => throw new InvalidOperationException($"Unhandled auth mode '{mode}'."),
    };
}
