using Comms.App.Abstractions;
using Comms.App.Exceptions;

namespace Comms.App.Factories
{
    public sealed class ChannelFactory(IServiceProvider provider) : IChannelFactory
    {
        private readonly IServiceProvider _provider = provider;

        public INotificationChannel Get(string channelId)
        {
            var channel = _provider.GetKeyedService<INotificationChannel>(channelId);
            if (channel is null)
            {
                throw new UnknownChannelException(channelId);
            }

            return channel;
        }
    }
}
