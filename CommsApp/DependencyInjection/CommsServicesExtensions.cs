using Comms.App.Abstractions;
using Comms.App.Factories;
using Comms.App.Services;

namespace Comms.App.DependencyInjection;

public static partial class ServicesExtensions
{
    public static void AddCommsServices(this IServiceCollection services)
    {
        services.AddSingleton<IChannelFactory, ChannelFactory>();
        services.AddSingleton<IForumTopicFactory, ForumTopicFactory>();

        services.AddSingleton<ICorrelationTokenService, CorrelationTokenService>();

        services.AddSingleton<IChannelAccessAuthorizer, ChannelAccessAuthorizer>();
    }
}
