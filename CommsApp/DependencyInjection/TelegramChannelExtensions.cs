using Comms.App.Abstractions;
using Comms.App.Channels.Telegram;
using Comms.Types.Configurations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Logging;
using Polly;
using Telegram.Bot;

namespace Comms.App.DependencyInjection;

public static partial class ServicesExtensions
{
    public static void AddTelegramChannels(this IServiceCollection services, IConfiguration configuration)
    {
        var settings = configuration.GetSection(CommsSettings.SectionName).Get<CommsSettings>() ?? new CommsSettings();

        // The decode -> verify -> complete -> answer path is shared by both inbound transports
        // (long-poll and webhook), so it is registered once regardless of any channel's mode.
        services.AddSingleton<ITelegramUpdateProcessor, TelegramUpdateProcessor>();

        var seenLongPollTokens = new HashSet<string>(StringComparer.Ordinal);
        var seenWebhookTokens = new HashSet<string>(StringComparer.Ordinal);
        var droppedChannels = new List<string>();

        foreach (var (channelId, channelSettings) in settings.Channels)
        {
            if (!TelegramChannelOptions.TryFromChannel(channelId, channelSettings, out var options))
            {
                // Configured but invalid — skip it, but record it so startup logs a warning
                // instead of failing silently (see DroppedTelegramChannelWarner).
                droppedChannels.Add(channelId);
                continue;
            }

            // The notification channel is registered for every Telegram channel regardless of
            // transport so sends work in both LongPoll and Webhook modes.
            RegisterChannel(services, channelId, options);

            // One bot token = one inbound consumer (ADR-0002). Dedupe per mode so two channels
            // sharing a token do not start two competing consumers.
            switch (options.Mode)
            {
                case TelegramTransportMode.LongPoll:
                    if (seenLongPollTokens.Add(options.BotToken))
                    {
                        RegisterLongPollReceiver(services, options);
                    }

                    break;

                case TelegramTransportMode.Webhook:
                    if (seenWebhookTokens.Add(options.BotToken))
                    {
                        RegisterWebhookRegistrar(services, options);
                    }

                    break;
            }
        }

        if (droppedChannels.Count > 0)
        {
            services.AddSingleton<IHostedService>(sp => new DroppedTelegramChannelWarner(
                droppedChannels,
                sp.GetRequiredService<ILogger<DroppedTelegramChannelWarner>>()));
        }

        // Forum-topic creation/closing targets a specific channel's chat; bind the unkeyed
        // IForumTopicService (used by CommsController) to the DefaultChannel so constructor
        // injection resolves a concrete chat without a per-call key.
        if (!string.IsNullOrWhiteSpace(settings.DefaultChannel)
            && settings.Channels.ContainsKey(settings.DefaultChannel))
        {
            services.AddSingleton<IForumTopicService>(sp =>
                sp.GetRequiredKeyedService<IForumTopicService>(settings.DefaultChannel));
        }
    }

    // The per-channel named HttpClient that the keyed ITelegramBotClient is built on. Exposed so the
    // resilience pipeline can be exercised through IHttpClientFactory in tests at the message-handler
    // seam (a faked ITelegramBotClient sits above the HttpClient and bypasses the pipeline entirely).
    internal static string TelegramHttpClientName(string channelId) => $"telegram-{channelId}";

    private static void RegisterChannel(
        IServiceCollection services, string channelId, TelegramChannelOptions options)
    {
        RegisterResilientTelegramHttpClient(services, channelId);

        services.AddKeyedSingleton<ITelegramBotClient>(
            channelId,
            (sp, _) =>
            {
                var httpClient = sp.GetRequiredService<IHttpClientFactory>()
                    .CreateClient(TelegramHttpClientName(channelId));
                return new TelegramBotClient(options.BotToken, httpClient);
            });

        services.AddKeyedSingleton(channelId, (_, _) => options);

        services.AddKeyedSingleton<INotificationChannel>(
            channelId,
            (sp, key) => new TelegramNotificationChannel(
                sp.GetRequiredKeyedService<ITelegramBotClient>(key),
                sp.GetRequiredKeyedService<TelegramChannelOptions>(key),
                sp.GetRequiredService<ISentMessageStore>(),
                sp.GetRequiredService<ILogger<TelegramNotificationChannel>>()));

        services.AddKeyedSingleton<IForumTopicService>(
            channelId,
            (sp, key) => new TelegramForumTopicService(
                sp.GetRequiredKeyedService<ITelegramBotClient>(key),
                sp.GetRequiredKeyedService<TelegramChannelOptions>(key)));
    }

    private static void RegisterResilientTelegramHttpClient(IServiceCollection services, string channelId)
    {
        var httpClientBuilder = services
            .AddHttpClient(TelegramHttpClientName(channelId))
            // Telegram.Bot derives the getUpdates server-side long-poll timeout as floor(HttpClient.Timeout)
            // seconds, so the client timeout must be strictly GREATER than that integer floor; the fractional
            // 0.5s buffer is the margin that stops the client cancelling the in-flight poll exactly as the
            // server returns. The retry pipeline below (RETRY-ONLY, no timeout strategy) shares this single
            // Timeout budget, so a genuine transient mid-poll consumes poll time rather than extending it.
            .ConfigureHttpClient(c => c.Timeout = TimeSpan.FromSeconds(110.5))
            // The client is captured in a keyed singleton, so rotate pooled connections to avoid DNS
            // staleness over the host's lifetime.
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
            {
                PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            });

        httpClientBuilder.AddResilienceHandler("telegram", builder => builder.AddRetry(new HttpRetryStrategyOptions
        {
            // Default ShouldHandle (HttpClientResiliencePredicates.IsTransient) already covers
            // 408/429/5xx + HttpRequestException + TimeoutRejectedException; ShouldRetryAfterHeader
            // defaults true, so 429 Retry-After is honored.
            MaxRetryAttempts = 3,
            BackoffType = DelayBackoffType.Exponential,
            UseJitter = true,
        }));
    }

    private static void RegisterLongPollReceiver(IServiceCollection services, TelegramChannelOptions options)
    {
        services.AddSingleton<IHostedService>(sp => new TelegramInboundReceiver(
            sp.GetRequiredKeyedService<ITelegramBotClient>(options.ChannelId),
            sp.GetRequiredService<ITelegramUpdateProcessor>(),
            sp.GetRequiredKeyedService<TelegramChannelOptions>(options.ChannelId),
            sp.GetRequiredService<ILogger<TelegramInboundReceiver>>()));
    }

    private static void RegisterWebhookRegistrar(IServiceCollection services, TelegramChannelOptions options)
    {
        services.AddSingleton<IHostedService>(sp => new TelegramWebhookRegistrar(
            sp.GetRequiredKeyedService<ITelegramBotClient>(options.ChannelId),
            sp.GetRequiredKeyedService<TelegramChannelOptions>(options.ChannelId),
            sp.GetRequiredService<ILogger<TelegramWebhookRegistrar>>()));
    }
}
