namespace Comms.App.Abstractions
{
    public interface IChannelFactory
    {
        INotificationChannel Get(string channelId);
    }
}
