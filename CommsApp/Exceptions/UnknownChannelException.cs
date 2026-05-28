namespace Comms.App.Exceptions
{
    public sealed class UnknownChannelException(string channelId)
        : Exception($"No notification channel is registered for channel id '{channelId}'.")
    {
        public string ChannelId { get; } = channelId;
    }
}
