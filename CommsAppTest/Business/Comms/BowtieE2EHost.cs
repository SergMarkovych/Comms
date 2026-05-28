using Comms.App.Abstractions;
using Comms.App.Data.Requests;
using Comms.App.DependencyInjection;
using Comms.App.Engine;
using Comms.Types.Configurations;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Comms.Tests.Business.Comms
{
    // End-to-end host for the bowtie-knot suite. The engine, store, and correlation token
    // service are the REAL implementations -- they ARE the system under test. Only the
    // outbound channel is faked: it captures the minted token + request + offered options
    // instead of calling Telegram, so a test can replay the human's tap through the real
    // inbound path (engine.CompleteAsync).
    //
    // Two backing-store shapes are supported:
    //   * InMemory  -> isolated per host (default), fast, used by scenarios 1/3/4.
    //   * Sqlite    -> file-backed, survives across host instances. Scenario 2 (restart)
    //                  builds two hosts over the SAME file to prove the durable row, not the
    //                  in-memory TaskCompletionSource, is the source of truth.
    public sealed class BowtieE2EHost : IDisposable
    {
        public const string ChannelId = "telegram";
        private const string SigningKey = "bowtie-e2e-signing-key";

        private readonly ServiceProvider _provider;

        private BowtieE2EHost(ServiceProvider provider, FakeNotificationChannel fakeChannel)
        {
            _provider = provider;
            FakeChannel = fakeChannel;
        }

        public FakeNotificationChannel FakeChannel { get; }

        public static BowtieE2EHost InMemory(
            TimeSpan? defaultTimeout = null,
            OnTimeout defaultOnTimeout = OnTimeout.Reject)
        {
            var settings = BuildSettings(StoreKind.InMemory, defaultTimeout, defaultOnTimeout);

            return Build(settings, services =>
                services.AddSingleton<IPendingRequestStore, InMemoryPendingRequestStore>());
        }

        // Builds a host whose engine resolves the real SqlitePendingRequestStore (scope-per-request,
        // exactly as production) against the given file path. Recreating a host over the same path
        // simulates a process restart with the durable row intact.
        public static BowtieE2EHost Sqlite(
            string connectionString,
            TimeSpan? defaultTimeout = null,
            OnTimeout defaultOnTimeout = OnTimeout.Reject)
        {
            var settings = BuildSettings(StoreKind.Sqlite, defaultTimeout, defaultOnTimeout);

            return Build(settings, services =>
            {
                services.AddDbContext<PendingRequestContext>(options => options.UseSqlite(connectionString));
                services.AddScoped<IPendingRequestStore, SqlitePendingRequestStore>();
            });
        }

        public T GetRequiredService<T>()
        {
            return _provider.GetRequiredService<T>();
        }

        // The sweeper is a BackgroundService; in tests it is driven explicitly one tick at a
        // time via SweepOnceAsync rather than left to its PeriodicTimer, keeping the timeout
        // scenario deterministic.
        public TimeoutSweeper Sweeper => _provider.GetRequiredService<TimeoutSweeper>();

        public void Dispose()
        {
            _provider.Dispose();
        }

        private static BowtieE2EHost Build(
            CommsSettings settings, Action<IServiceCollection> registerStore)
        {
            var fakeChannel = new FakeNotificationChannel();

            var services = new ServiceCollection();

            services.AddSingleton<IOptions<CommsSettings>>(Options.Create(settings));
            services.AddLogging();
            services.AddCommsServices();
            services.AddApplicationServices();

            registerStore(services);

            // Real engine (concrete + interface point at the same singleton, as in production)
            // plus the real sweeper, registered concretely so a test can drive SweepOnceAsync.
            services.TryAddSingletonEngine();
            services.AddCommsFacade();

            // Outbound channel is the ONLY fake. Keyed exactly as ChannelFactory looks it up.
            services.AddKeyedSingleton<INotificationChannel>(ChannelId, fakeChannel);

            var provider = services.BuildServiceProvider();

            if (settings.Store == StoreKind.Sqlite)
            {
                using var scope = provider.CreateScope();
                scope.ServiceProvider.GetRequiredService<PendingRequestContext>().Database.EnsureCreated();
            }

            return new BowtieE2EHost(provider, fakeChannel);
        }

        private static CommsSettings BuildSettings(
            StoreKind store, TimeSpan? defaultTimeout, OnTimeout defaultOnTimeout)
        {
            return new CommsSettings
            {
                DefaultChannel = ChannelId,
                SigningKey = SigningKey,
                Store = store,
                Requests = new RequestOptions
                {
                    DefaultTimeout = defaultTimeout ?? TimeSpan.FromMinutes(5),
                    DefaultOnTimeout = defaultOnTimeout,
                    SweepInterval = TimeSpan.FromMilliseconds(50),
                },
            };
        }
    }

    internal static class BowtieEngineRegistration
    {
        // Mirrors AddApprovalEngine (same-singleton wiring) but also exposes the concrete
        // TimeoutSweeper so tests can call SweepOnceAsync deterministically instead of relying
        // on the hosted-service PeriodicTimer.
        public static void TryAddSingletonEngine(this IServiceCollection services)
        {
            services.AddSingleton<ApprovalEngine>();
            services.AddSingleton<IApprovalEngine>(sp => sp.GetRequiredService<ApprovalEngine>());
            services.AddSingleton<TimeoutSweeper>();
        }
    }
}
