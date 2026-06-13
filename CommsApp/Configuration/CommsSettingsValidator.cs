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
            else if (!string.IsNullOrWhiteSpace(options.DefaultChannel)
                && !TelegramChannelOptions.TryFromChannel(
                    options.DefaultChannel, options.Channels[options.DefaultChannel], out _))
            {
                // The DefaultChannel exists by key but its settings do not form a registerable channel,
                // so AddTelegramChannels skips it and its keyed INotificationChannel/IForumTopicService
                // are never registered. The unkeyed IForumTopicService alias would still bind to the now-
                // missing keyed service, throwing on the first request (HTTP 500) instead of here. Fail
                // fast at startup so the misconfiguration crashes the host loudly rather than per-request.
                failures.Add(
                    $"Comms.DefaultChannel '{options.DefaultChannel}' is present in Comms.Channels but its "
                    + "settings are incomplete, so the channel cannot be registered. A LongPoll channel "
                    + "requires Mode plus BotToken and ChatId; a Webhook channel additionally requires "
                    + "WebhookUrl and WebhookSecretToken.");
            }

            return failures.Count > 0
                ? ValidateOptionsResult.Fail(failures)
                : ValidateOptionsResult.Success;
        }
    }
}
