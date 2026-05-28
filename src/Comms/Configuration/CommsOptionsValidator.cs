using Microsoft.Extensions.Options;

namespace Comms.Configuration;

public sealed class CommsOptionsValidator : IValidateOptions<CommsOptions>
{
    public ValidateOptionsResult Validate(string? name, CommsOptions options)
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

        return failures.Count > 0
            ? ValidateOptionsResult.Fail(failures)
            : ValidateOptionsResult.Success;
    }
}
