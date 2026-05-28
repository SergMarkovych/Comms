using Comms.App.Data;
using Microsoft.EntityFrameworkCore;

namespace Comms.App.DependencyInjection;

public static partial class ServicesExtensions
{
    public static void AddDbContexts(this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("Default");

        services.AddDbContext<CommsContext>(options => options.UseSqlServer(connectionString));
    }
}
