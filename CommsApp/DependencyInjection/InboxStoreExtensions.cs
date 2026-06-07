using Comms.App.Abstractions;
using Comms.App.Data.Inbox;

namespace Comms.App.DependencyInjection;

public static partial class ServicesExtensions
{
    // Registers the AB#363 inbound transport through its interface. Singleton because the cursor
    // sequence and new-message signal must be shared across requests (same lifetime rationale as
    // the InMemory pending store). A durable EF-backed IInboxStore is the documented upgrade and
    // would swap in here without touching callers.
    public static void AddInboxStore(this IServiceCollection services)
    {
        services.AddSingleton<IInboxStore, InMemoryInboxStore>();
    }
}
