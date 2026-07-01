using Comms.App.Abstractions;
using Comms.App.Data.Sent;
using Comms.Types.Configurations;
using Microsoft.EntityFrameworkCore;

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
    }
}
