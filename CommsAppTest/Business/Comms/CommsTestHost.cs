using Comms.App.Abstractions;
using Comms.App.Data.Requests;
using Comms.App.DependencyInjection;
using Comms.Types.Configurations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Comms.Tests.Business.Comms
{
    public sealed class CommsTestHost
    {
        public const string ChannelId = "telegram";

        private readonly ServiceProvider _provider;

        public CommsTestHost()
        {
            FakeChannel = new FakeNotificationChannel();
            FakeForumTopics = new FakeForumTopicService();

            var services = new ServiceCollection();

            services.AddSingleton<IOptions<CommsSettings>>(Options.Create(new CommsSettings
            {
                DefaultChannel = ChannelId,
                SigningKey = "comms-api-integration-signing-key",
                Store = StoreKind.InMemory,
            }));

            services.AddLogging();
            services.AddCommsServices();
            services.AddApplicationServices();
            services.AddSingleton<IPendingRequestStore, InMemoryPendingRequestStore>();
            services.AddApprovalEngine();
            services.AddCommsFacade();

            // Substitute the real Telegram channel with a fake, keyed exactly as the factory looks it up.
            services.AddKeyedSingleton<INotificationChannel>(ChannelId, FakeChannel);

            services.AddSingleton<IForumTopicService>(FakeForumTopics);

            _provider = services.BuildServiceProvider();
        }

        public FakeNotificationChannel FakeChannel { get; }

        public FakeForumTopicService FakeForumTopics { get; }

        public T GetRequiredService<T>()
        {
            return _provider.GetRequiredService<T>();
        }
    }
}
