using System.Collections.Concurrent;
using Comms.App.Abstractions;
using Comms.Messages;

namespace Comms.Tests.Business.Comms
{
    public sealed class FakeForumTopicService : IForumTopicService
    {
        public const int ThreadId = 4242;

        public ConcurrentQueue<string> Created { get; } = new();

        public ConcurrentQueue<int> Closed { get; } = new();

        public Task<Result<int>> CreateAsync(string name, CancellationToken ct)
        {
            Created.Enqueue(name);
            return Task.FromResult(Result<int>.Ok(ThreadId));
        }

        public Task<Result> CloseAsync(int messageThreadId, CancellationToken ct)
        {
            Closed.Enqueue(messageThreadId);
            return Task.FromResult(Result.Ok());
        }
    }
}
