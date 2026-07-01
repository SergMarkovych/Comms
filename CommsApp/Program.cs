using Comms.App.Data;
using Comms.App.Data.Inbox;
using Comms.App.Data.Requests;
using Comms.App.Data.Sent;
using Comms.Types.Configurations;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CommsApp
{
    public class Program
    {
        public static void Main(string[] args)
        {
            var host = CreateHostBuilder(args).Build();

            using (var scope = host.Services.CreateScope())
            {
                var services = scope.ServiceProvider;
                var context = services.GetService<CommsContext>();
                var loggerFactory = services.GetRequiredService<ILoggerFactory>();
                var schemaLogger = loggerFactory.CreateLogger("SqliteSchemaReconciler");
                var startupLogger = loggerFactory.CreateLogger("CommsApp.Startup");

                var configuration = services.GetRequiredService<IConfiguration>();
                var commsSection = configuration.GetSection(CommsSettings.SectionName);
                var storeKind = commsSection.GetValue<StoreKind>(nameof(CommsSettings.Store));
                var channelCount = commsSection.GetSection(nameof(CommsSettings.Channels)).GetChildren().Count();
                var environmentName = services.GetRequiredService<IHostEnvironment>().EnvironmentName;

                // Uncomment once ConnectionStrings:Default is set and the first migration exists.
                // Left commented so the freshly scaffolded app boots without a real SQL connection.
                // context.Database.Migrate();

                // The durable pending-request store (Sqlite/Shared) has no migrations; create its
                // schema on startup so the bowtie store works out of the box. Null for InMemory.
                var pendingContext = services.GetService<PendingRequestContext>();
                pendingContext?.Database.EnsureCreated();

                // SQLite over the Azure Files SMB mount needs WAL journal mode; the default
                // rollback journal takes exclusive locks that stall/corrupt over SMB. Persisted
                // in the db file, so setting it once on startup is enough. Skip for InMemory.
                if (pendingContext is not null && pendingContext.Database.IsSqlite())
                {
                    pendingContext.Database.ExecuteSqlRaw("PRAGMA journal_mode=WAL;");
                    SqliteSchemaReconciler.EnsureModelColumns(
                        pendingContext, typeof(PendingRequestRow), schemaLogger);
                }

                // The durable inbox store (Sqlite/Shared) likewise has no migrations; create its
                // schema on startup. The singleton store consumes IDbContextFactory<InboxContext>, so
                // resolve the factory (null for InMemory) and create a one-off context here.
                var inboxFactory = services.GetService<IDbContextFactory<InboxContext>>();
                if (inboxFactory is not null)
                {
                    using var inboxContext = inboxFactory.CreateDbContext();
                    inboxContext.Database.EnsureCreated();

                    if (inboxContext.Database.IsSqlite())
                    {
                        inboxContext.Database.ExecuteSqlRaw("PRAGMA journal_mode=WAL;");
                        SqliteSchemaReconciler.EnsureModelColumns(
                            inboxContext, typeof(InboxRow), schemaLogger);
                    }
                }

                var sentFactory = services.GetService<IDbContextFactory<SentMessageContext>>();
                if (sentFactory is not null)
                {
                    using var sentContext = sentFactory.CreateDbContext();
                    sentContext.Database.EnsureCreated();

                    if (sentContext.Database.IsSqlite())
                    {
                        sentContext.Database.ExecuteSqlRaw("PRAGMA journal_mode=WAL;");
                        SqliteSchemaReconciler.EnsureModelColumns(
                            sentContext, typeof(SentMessageRow), schemaLogger);

                        // AB#758: the reconciler adds missing columns only, not indexes. The retention
                        // sweep filters on SentAt, so ensure its index exists on pre-existing DBs too
                        // (fresh DBs get it from OnModelCreating via EnsureCreated above).
                        sentContext.Database.ExecuteSqlRaw(
                            "CREATE INDEX IF NOT EXISTS \"ix_SentMessages_SentAt\" ON \"SentMessages\" (\"SentAt\");");
                    }
                }

                startupLogger.LogInformation(
                    "Durable store initialized (StoreKind={StoreKind}).", storeKind);

                startupLogger.LogInformation(
                    "Comms starting (Environment={Environment}, StoreKind={StoreKind}, Channels={ChannelCount}).",
                    environmentName, storeKind, channelCount);
            }

            host.Run();
        }

        public static IHostBuilder CreateHostBuilder(string[] args) =>
            Host.CreateDefaultBuilder(args)
                .ConfigureWebHostDefaults(webBuilder =>
                {
                    webBuilder.UseStartup<Startup>();
                })
                // Catch DI registration mistakes (missing dependencies, captive scope leaks)
                // at startup instead of runtime. ValidateOnBuild walks every registration;
                // ValidateScopes prevents singletons from capturing scoped services.
                .UseDefaultServiceProvider((context, options) =>
                {
                    options.ValidateScopes = context.HostingEnvironment.IsDevelopment();
                    options.ValidateOnBuild = true;
                });
    }
}
