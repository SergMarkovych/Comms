using Comms.App.Channels.Telegram;
using Comms.Types.Configurations;
using Microsoft.Extensions.Options;

namespace Comms.App.Configuration
{
    public sealed class CommsSettingsValidator : IValidateOptions<CommsSettings>
    {
        public ValidateOptionsResult Validate(string name, CommsSettings options)
        {
            var failures = new List<string>();

            if (string.IsNullOrWhiteSpace(options.SigningKey))
            {
                failures.Add(
                    "Comms.SigningKey is required (the correlation-token HMAC signing key); "
                    + "supply it from configuration or an environment variable.");
            }

            if (!string.IsNullOrWhiteSpace(options.DefaultChannel)
                && !options.Channels.ContainsKey(options.DefaultChannel))
            {
                failures.Add(
                    $"Comms.DefaultChannel '{options.DefaultChannel}' is not present in Comms.Channels.");
            }

            // Any channel an operator lists in Comms.Channels but mis-configures is skipped by
            // AddTelegramChannels, so its keyed INotificationChannel/IForumTopicService are never
            // registered: the unkeyed IForumTopicService alias then dangles (HTTP 500 on first use of
            // the DefaultChannel) or the channel silently never delivers (a non-default channel). Fail
            // fast at startup for every unregisterable channel so the misconfiguration crashes the host
            // loudly rather than per-request. This loop subsumes the DefaultChannel registerability
            // check; only the DefaultChannel presence check above is kept separate.
            foreach (var (channelId, settings) in options.Channels)
            {
                if (!TelegramChannelOptions.TryFromChannel(channelId, settings, out _))
                {
                    failures.Add(
                        $"Comms.Channels channel '{channelId}' is present in Comms.Channels but its "
                        + "settings are incomplete, so the channel cannot be registered. A LongPoll channel "
                        + "requires Mode plus BotToken and ChatId; a Webhook channel additionally requires "
                        + "WebhookUrl and WebhookSecretToken.");
                }
            }

            // AB#758: the retention sweeper's PeriodicTimer requires a strictly positive interval.
            // RetentionDays <= 0 is a valid config (retention disabled), so only the interval is bound.
            if (options.Sent.SweepInterval <= TimeSpan.Zero)
            {
                failures.Add(
                    "Comms.Sent.SweepInterval must be greater than zero (the retention sweep period).");
            }

            return failures.Count > 0
                ? ValidateOptionsResult.Fail(failures)
                : ValidateOptionsResult.Success;
        }
    }
}
