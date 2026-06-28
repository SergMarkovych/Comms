using Comms.App.Abstractions;
using Comms.App.Exceptions;

namespace Comms.App.Factories
{
    public sealed class ForumTopicFactory(IServiceProvider provider) : IForumTopicFactory
    {
        private readonly IServiceProvider _provider = provider;

        public IForumTopicService Get(string channelId)
        {
            var service = _provider.GetKeyedService<IForumTopicService>(channelId);
            if (service is null)
            {
                throw new UnknownChannelException(channelId);
            }

            return service;
        }
    }
}
