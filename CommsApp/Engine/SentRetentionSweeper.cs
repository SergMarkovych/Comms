using Comms.App.Data.Sent;
using Comms.Types.Configurations;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Comms.App.Engine
{
    // AB#758: age-based retention for the append-only SentMessages store. RecordAsync stays a clean
    // append; this sweeper amortizes the deletes on a background PeriodicTimer, mirroring TimeoutSweeper.
    public sealed class SentRetentionSweeper(
        IServiceScopeFactory scopeFactory,
        IOptions<CommsSettings> settings,
        TimeProvider timeProvider,
        ILogger<SentRetentionSweeper> logger) : BackgroundService
    {
        private readonly TimeSpan _interval = settings.Value.Sent.SweepInterval;
        private readonly int _retentionDays = settings.Value.Sent.RetentionDays;

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            using var timer = new PeriodicTimer(_interval, timeProvider);

            while (!stoppingToken.IsCancellationRequested
                   && await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                try
                {
                    await TrimOnceAsync(stoppingToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, "Sent-message retention sweep failed; will retry on next tick.");
                }
            }
        }

        public async Task TrimOnceAsync(CancellationToken ct)
        {
            // Fail-safe: a zero/negative RetentionDays disables retention. Never mass-delete on a bad
            // or unset config.
            if (_retentionDays <= 0)
            {
                return;
            }

            var cutoff = timeProvider.GetUtcNow() - TimeSpan.FromDays(_retentionDays);

            using var scope = scopeFactory.CreateScope();
            var contextFactory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<SentMessageContext>>();

            await using var context = await contextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

            // Set-based delete via raw SQL: EF Core's SQLite provider cannot translate a DateTimeOffset
            // comparison (the append store at SqliteSentMessageStore also orders SentAt client-side for
            // the same reason). Binding `cutoff` as a DateTimeOffset parameter serializes it with the
            // identical TEXT format Microsoft.Data.Sqlite used to store the column, so the WHERE is
            // format-aligned, uses ix_SentMessages_SentAt, and correctly picks strictly-older rows.
            var removed = await context.Database
                .ExecuteSqlRawAsync(
                    "DELETE FROM \"SentMessages\" WHERE \"SentAt\" < {0}",
                    [cutoff],
                    ct)
                .ConfigureAwait(false);

            if (removed > 0)
            {
                logger.LogInformation(
                    "Sent-message retention trimmed {Removed} row(s) older than {Cutoff:o}.", removed, cutoff);
            }
            else
            {
                logger.LogDebug("Sent-message retention swept; nothing older than {Cutoff:o}.", cutoff);
            }
        }
    }
}
