using Comms.App.Abstractions;
using Comms.App.Channels.Telegram;
using Comms.App.Engine;
using Comms.Types.Configurations;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Telegram.Bot;

namespace Comms.App.DependencyInjection;

public static partial class ServicesExtensions
{
    public static void AddTelegramChannels(this IServiceCollection services, IConfiguration configuration)
    {
        var settings = configuration.GetSection(CommsSettings.SectionName).Get<CommsSettings>() ?? new CommsSettings();

        var seenTokens = new HashSet<string>(StringComparer.Ordinal);

        foreach (var (channelId, channelSettings) in settings.Channels)
        {
            if (!TelegramChannelOptions.TryFromChannel(channelId, channelSettings, out var options))
            {
                continue;
            }

            // The notification channel is registered for every Telegram channel regardless of
            // transport so sends work in both LongPoll and Webhook modes.
            RegisterChannel(services, channelId, options);

            // Only LongPoll owns an in-process inbound consumer here; Webhook inbound is T6/AB#225.
            if (!Enum.TryParse<TelegramTransportMode>(channelSettings.Mode, ignoreCase: true, out var mode)
                || mode != TelegramTransportMode.LongPoll)
            {
                continue;
            }

            // One bot token = one inbound consumer (ADR-0002). Dedupe so two channels sharing a
            // token do not start two competing long-poll loops.
            if (seenTokens.Add(options.BotToken))
            {
                RegisterLongPollReceiver(services, options);
            }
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
    }

    private static void RegisterLongPollReceiver(IServiceCollection services, TelegramChannelOptions options)
    {
        services.AddSingleton<IHostedService>(sp => new TelegramInboundReceiver(
            sp.GetRequiredKeyedService<ITelegramBotClient>(options.ChannelId),
            sp.GetRequiredService<IApprovalEngine>(),
            sp.GetRequiredService<ICorrelationTokenService>(),
            sp.GetRequiredService<ILogger<TelegramInboundReceiver>>()));
    }
}
