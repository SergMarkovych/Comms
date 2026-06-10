using Comms.App.Abstractions;
using Comms.App.Channels.Telegram;
using Comms.Types.Configurations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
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

    private static void RegisterChannel(
        IServiceCollection services, string channelId, TelegramChannelOptions options)
    {
        services.AddKeyedSingleton<ITelegramBotClient>(
            channelId, (_, _) => new TelegramBotClient(options.BotToken));

        services.AddKeyedSingleton(channelId, (_, _) => options);

        services.AddKeyedSingleton<INotificationChannel>(
            channelId,
            (sp, key) => new TelegramNotificationChannel(
                sp.GetRequiredKeyedService<ITelegramBotClient>(key),
                sp.GetRequiredKeyedService<TelegramChannelOptions>(key)));

        services.AddKeyedSingleton<IForumTopicService>(
            channelId,
            (sp, key) => new TelegramForumTopicService(
                sp.GetRequiredKeyedService<ITelegramBotClient>(key),
                sp.GetRequiredKeyedService<TelegramChannelOptions>(key)));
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
