namespace Comms.Abstractions;

public interface IChannelFactory
{
    INotificationChannel Get(string channelId);
}
