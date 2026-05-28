namespace Comms.Configuration;

public sealed class RequestPolicy
{
    public TimeSpan? Timeout { get; set; }

    public OnTimeout? OnTimeout { get; set; }
}
