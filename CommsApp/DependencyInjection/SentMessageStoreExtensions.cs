using Comms.App.Abstractions;
using Comms.App.Data.Sent;
using Comms.App.Engine;
using Comms.Types.Configurations;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;

namespace Comms.App.DependencyInjection;

public static partial class ServicesExtensions
{
    public static void AddSentMessageStore(this IServiceCollection services, IConfiguration configuration)
    {
        var store = configuration
            .GetSection(CommsSettings.SectionName)
            .GetValue<StoreKind>(nameof(CommsSettings.Store));

        if (store == StoreKind.InMemory)
        {
            services.AddSingleton<ISentMessageStore, InMemorySentMessageStore>();
            return;
        }

        var connectionString = configuration.GetConnectionString("CommsSent");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            connectionString = "Data Source=comms-sent.db";
        }

        services.AddDbContextFactory<SentMessageContext>(options => options.UseSqlite(connectionString));
        services.AddSingleton<ISentMessageStore, SqliteSentMessageStore>();

        // AB#758: age-based retention only applies to the durable SQLite store; InMemory has no
        // unbounded-DB problem, so the sweeper is not registered there.
        services.AddHostedService<SentRetentionSweeper>();
    }
}
