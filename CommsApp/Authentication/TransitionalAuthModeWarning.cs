using Microsoft.Extensions.Hosting;

namespace Comms.App.DependencyInjection
{
    internal sealed partial class TransitionalAuthModeWarning(
        ILogger<TransitionalAuthModeWarning> logger) : IHostedService
    {
        public Task StartAsync(CancellationToken cancellationToken)
        {
            LogTransitional(logger);
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        [LoggerMessage(
            Level = LogLevel.Warning,
            Message = "Comms:Auth:Mode is 'Both' — the API key AND Entra JWT are accepted. This is a "
                + "transitional migration window only; flip to 'Entra' and retire the API key once every "
                + "consumer is on JWT.")]
        private static partial void LogTransitional(ILogger logger);
    }
}
