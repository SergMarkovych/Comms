using Comms.Messages;

namespace Comms.App.Abstractions
{
    public interface IForumTopicService
    {
        Task<Result<int>> CreateAsync(string name, CancellationToken ct);

        Task<Result> CloseAsync(int messageThreadId, CancellationToken ct);
    }
}
