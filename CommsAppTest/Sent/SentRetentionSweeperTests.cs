using Comms.App.Abstractions;
using Comms.App.Data.Sent;
using Comms.App.Engine;
using Comms.Models;
using Comms.Tests.Store;
using Comms.Types.Configurations;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Comms.Tests.Sent
{
    [TestClass]
    public class SentRetentionSweeperTests
    {
        private FixedTimeProvider _time;
        private string _dbPath;
        private string _connectionString;
        private ServiceProvider _provider;

        [TestInitialize]
        public void Initialize()
        {
            _time = new FixedTimeProvider(new DateTimeOffset(2026, 6, 30, 12, 0, 0, TimeSpan.Zero));
            _dbPath = Path.Combine(Path.GetTempPath(), $"comms-sent-ret-{Guid.NewGuid():N}.db");
            _connectionString = $"Data Source={_dbPath}";

            using var context = NewContext();
            context.Database.EnsureCreated();
            context.Database.ExecuteSqlRaw("PRAGMA journal_mode=WAL;");

            var services = new ServiceCollection();
            services.AddDbContextFactory<SentMessageContext>(options => options.UseSqlite(_connectionString));
            _provider = services.BuildServiceProvider();
        }

        [TestCleanup]
        public void Cleanup()
        {
            _provider?.Dispose();
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (File.Exists(_dbPath))
            {
                File.Delete(_dbPath);
            }
        }

        [TestMethod]
        public async Task TrimOnce_DeletesRowsOlderThanRetention_KeepsNewer()
        {
            var now = _time.GetUtcNow();
            // RetentionDays = 30 => cutoff = now - 30d. Seed one clearly-old row and one fresh row.
            await Seed(1, now.AddDays(-45)).ConfigureAwait(false);
            await Seed(2, now).ConfigureAwait(false);

            await NewSweeper(retentionDays: 30).TrimOnceAsync(CancellationToken.None).ConfigureAwait(false);

            var remaining = await RemainingMessageIds().ConfigureAwait(false);
            CollectionAssert.AreEquivalent(
                new long[] { 2 },
                remaining,
                "The 45-day-old row must be trimmed; the fresh row must survive.");
        }

        [TestMethod]
        public async Task TrimOnce_RowExactlyAtCutoff_IsRetained()
        {
            var now = _time.GetUtcNow();
            var cutoff = now - TimeSpan.FromDays(30);
            // Delete is strictly `< cutoff`, so a row stamped exactly at the cutoff survives.
            await Seed(1, cutoff).ConfigureAwait(false);
            await Seed(2, cutoff.AddTicks(-1)).ConfigureAwait(false);

            await NewSweeper(retentionDays: 30).TrimOnceAsync(CancellationToken.None).ConfigureAwait(false);

            var remaining = await RemainingMessageIds().ConfigureAwait(false);
            CollectionAssert.AreEquivalent(
                new long[] { 1 },
                remaining,
                "The row exactly at the cutoff is retained; the row one tick older is trimmed.");
        }

        [TestMethod]
        public async Task TrimOnce_RetentionDisabled_DeletesNothing()
        {
            var now = _time.GetUtcNow();
            await Seed(1, now.AddYears(-5)).ConfigureAwait(false);
            await Seed(2, now.AddYears(-1)).ConfigureAwait(false);

            // Fail-safe: RetentionDays = 0 disables retention; nothing may be deleted regardless of age.
            await NewSweeper(retentionDays: 0).TrimOnceAsync(CancellationToken.None).ConfigureAwait(false);

            var remaining = await RemainingMessageIds().ConfigureAwait(false);
            CollectionAssert.AreEquivalent(
                new long[] { 1, 2 },
                remaining,
                "With retention disabled the sweeper must delete nothing, even for very old rows.");
        }

        private SentRetentionSweeper NewSweeper(int retentionDays)
        {
            var settings = Options.Create(new CommsSettings
            {
                DefaultChannel = "telegram",
                SigningKey = "test-key",
                Sent = new SentOptions
                {
                    RetentionDays = retentionDays,
                    SweepInterval = TimeSpan.FromHours(1),
                },
            });

            return new SentRetentionSweeper(
                _provider.GetRequiredService<IServiceScopeFactory>(),
                settings,
                _time,
                NullLogger<SentRetentionSweeper>.Instance);
        }

        private async Task Seed(long messageId, DateTimeOffset sentAt)
        {
            ISentMessageStore store = new SqliteSentMessageStore(
                _provider.GetRequiredService<IDbContextFactory<SentMessageContext>>(), _time);

            await store.RecordAsync(
                new SentMessage
                {
                    MessageId = messageId,
                    ChatId = 100,
                    ChannelId = "cha",
                    Text = $"m{messageId}",
                    SentAt = sentAt,
                },
                CancellationToken.None).ConfigureAwait(false);
        }

        private async Task<long[]> RemainingMessageIds()
        {
            await using var context = NewContext();
            return await context.Messages
                .AsNoTracking()
                .Select(r => r.MessageId)
                .ToArrayAsync()
                .ConfigureAwait(false);
        }

        private SentMessageContext NewContext()
        {
            var options = new DbContextOptionsBuilder<SentMessageContext>()
                .UseSqlite(_connectionString)
                .Options;
            return new SentMessageContext(options);
        }
    }
}
