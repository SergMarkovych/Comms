namespace Comms.App.Abstractions
{
    // Resolves the per-channel IForumTopicService so a topic can be created/closed in a specific
    // channel's chat. Mirrors IChannelFactory; the unkeyed IForumTopicService remains the default.
    public interface IForumTopicFactory
    {
        IForumTopicService Get(string channelId);
    }
}
