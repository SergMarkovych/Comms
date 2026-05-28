using System.Collections.Concurrent;
using Comms.App.Abstractions;
using Comms.App.Data.Requests;
using Comms.Models;
using Microsoft.Extensions.DependencyInjection;

namespace Comms.App.Engine
{
    public sealed class ApprovalEngine(
        IServiceScopeFactory scopeFactory,
        ICorrelationTokenService tokenService,
        TimeProvider timeProvider) : IApprovalEngine
    {
        private static readonly TimeSpan RehydratePollInterval = TimeSpan.FromMilliseconds(250);

        private readonly ConcurrentDictionary<Guid, TaskCompletionSource<Answer>> _waiters = new();

        public async Task<PendingTicket> CreatePendingAsync(ApprovalRequest request, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(request);

            var token = tokenService.Mint(request.RequestId);

            // RunContinuationsAsynchronously keeps the completer (Telegram callback / sweeper)
            // from running the awaiter's continuation inline under any held lock.
            var waiter = new TaskCompletionSource<Answer>(TaskCreationOptions.RunContinuationsAsynchronously);
            _waiters[request.RequestId] = waiter;

            try
            {
                // Persist BEFORE returning so an inbound reply can never beat the durable row.
                await WithStoreAsync(
                    (store, c) => store.SaveAsync(request, token, c), ct).ConfigureAwait(false);
            }
            catch
            {
                _waiters.TryRemove(request.RequestId, out _);
                throw;
            }

            return new PendingTicket(request.RequestId, token);
        }

        public async Task<Answer> AwaitAnswerAsync(Guid requestId, TimeSpan maxWait, CancellationToken ct)
        {
            var resolved = await ReadResolvedAsync(requestId, ct).ConfigureAwait(false);
            if (resolved != null)
            {
                _waiters.TryRemove(requestId, out _);
                return resolved;
            }

            if (_waiters.TryGetValue(requestId, out var waiter))
            {
                return await WaitOnTcsAsync(requestId, waiter, maxWait, ct).ConfigureAwait(false);
            }

            return await PollStoreAsync(requestId, maxWait, ct).ConfigureAwait(false);
        }

        public async Task<bool> CompleteAsync(string token, ApprovalOption selected, CancellationToken ct)
        {
            if (!tokenService.TryVerify(token, out var requestId))
            {
                return false;
            }

            var answer = new Answer
            {
                RequestId = requestId,
                SelectedOption = selected,
                AnsweredAtUtc = timeProvider.GetUtcNow(),
                Outcome = AnswerOutcome.Answered,
            };

            var applied = await WithStoreAsync(
                (store, c) => store.TryCompleteAsync(requestId, answer, c), ct).ConfigureAwait(false);

            if (applied)
            {
                Resolve(requestId, answer);
            }

            return applied;
        }

        internal void Resolve(Guid requestId, Answer answer)
        {
            if (_waiters.TryRemove(requestId, out var waiter))
            {
                waiter.TrySetResult(answer);
            }
        }

        private async Task<Answer> WaitOnTcsAsync(
            Guid requestId,
            TaskCompletionSource<Answer> waiter,
            TimeSpan maxWait,
            CancellationToken ct)
        {
            using var delayCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var delay = Task.Delay(maxWait, timeProvider, delayCts.Token);

            // VSTHRD003: the TCS is completed by the channel reply / sweeper, not this call —
            // that producer/consumer hand-off is the whole point and RunContinuationsAsynchronously
            // removes the inline-continuation deadlock the rule guards against.
#pragma warning disable VSTHRD003
            var winner = await Task.WhenAny(waiter.Task, delay).ConfigureAwait(false);
            if (winner == waiter.Task)
            {
                delayCts.Cancel();
                return await waiter.Task.ConfigureAwait(false);
            }
#pragma warning restore VSTHRD003

            ct.ThrowIfCancellationRequested();

            // maxWait elapsed without the in-memory TCS firing. The completer may have applied
            // to the store on another node/process, so confirm against the durable row before
            // reporting "still pending" (null -> 204).
            return await ReadResolvedAsync(requestId, ct).ConfigureAwait(false);
        }

        private async Task<Answer> PollStoreAsync(Guid requestId, TimeSpan maxWait, CancellationToken ct)
        {
            var deadline = timeProvider.GetUtcNow() + maxWait;

            while (true)
            {
                var resolved = await ReadResolvedAsync(requestId, ct).ConfigureAwait(false);
                if (resolved != null)
                {
                    return resolved;
                }

                var remaining = deadline - timeProvider.GetUtcNow();
                if (remaining <= TimeSpan.Zero)
                {
                    return null;
                }

                var step = remaining < RehydratePollInterval ? remaining : RehydratePollInterval;
                await Task.Delay(step, timeProvider, ct).ConfigureAwait(false);
            }
        }

        private async Task<Answer> ReadResolvedAsync(Guid requestId, CancellationToken ct)
        {
            var row = await WithStoreAsync(
                (store, c) => store.GetRowAsync(requestId, c), ct).ConfigureAwait(false);

            return row == null ? null : PendingRequestMapper.ToAnswer(row);
        }

        private async Task<T> WithStoreAsync<T>(
            Func<IPendingRequestStore, CancellationToken, Task<T>> operation,
            CancellationToken ct)
        {
            using var scope = scopeFactory.CreateScope();
            var store = scope.ServiceProvider.GetRequiredService<IPendingRequestStore>();
            return await operation(store, ct).ConfigureAwait(false);
        }

        private async Task WithStoreAsync(
            Func<IPendingRequestStore, CancellationToken, Task> operation,
            CancellationToken ct)
        {
            using var scope = scopeFactory.CreateScope();
            var store = scope.ServiceProvider.GetRequiredService<IPendingRequestStore>();
            await operation(store, ct).ConfigureAwait(false);
        }
    }
}
