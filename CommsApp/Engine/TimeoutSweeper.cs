using Comms.App.Abstractions;
using Comms.App.Data.Requests;
using Comms.Models;
using Comms.Types.Configurations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Comms.App.Engine
{
    public sealed class TimeoutSweeper(
        IServiceScopeFactory scopeFactory,
        ApprovalEngine engine,
        IOptions<CommsSettings> settings,
        TimeProvider timeProvider,
        ILogger<TimeoutSweeper> logger) : BackgroundService
    {
        private readonly TimeSpan _interval = settings.Value.Requests.SweepInterval;

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            using var timer = new PeriodicTimer(_interval, timeProvider);

            while (!stoppingToken.IsCancellationRequested
                   && await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                try
                {
                    await SweepOnceAsync(stoppingToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, "Timeout sweep failed; will retry on next tick.");
                }
            }
        }

        public async Task SweepOnceAsync(CancellationToken ct)
        {
            var nowUtc = timeProvider.GetUtcNow();

            using var scope = scopeFactory.CreateScope();
            var store = scope.ServiceProvider.GetRequiredService<IPendingRequestStore>();

            var pending = await store.GetPendingRowsAsync(ct).ConfigureAwait(false);

            foreach (var row in pending)
            {
                if (row.Deadline > nowUtc)
                {
                    continue;
                }

                var answer = BuildTimeoutAnswer(row, nowUtc);

                var applied = await store.TryCompleteAsync(row.RequestId, answer, ct).ConfigureAwait(false);
                if (applied)
                {
                    engine.Resolve(row.RequestId, answer);
                }
            }
        }

        private static Answer BuildTimeoutAnswer(PendingRequestRow row, DateTimeOffset nowUtc)
        {
            // Fail-closed: an unparseable or absent default resolves to Reject (Deny) so a
            // destructive action is never auto-approved by a timeout.
            var onTimeout = Enum.TryParse<OnTimeout>(row.DefaultOnTimeout, out var parsed)
                ? parsed
                : OnTimeout.Reject;

            var selected = onTimeout == OnTimeout.Approve ? YesNo.Confirm : YesNo.Deny;

            return new Answer
            {
                RequestId = row.RequestId,
                SelectedOption = selected,
                AnsweredAtUtc = nowUtc,
                Outcome = AnswerOutcome.TimedOut,
            };
        }
    }
}
