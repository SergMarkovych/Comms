using System.Collections.Concurrent;
using Comms.App.Abstractions;
using Comms.Models;
using Comms.Types.Configurations;
using Microsoft.Extensions.Options;

namespace Comms.App.Data.Requests
{
    public class InMemoryPendingRequestStore(IOptions<CommsSettings> settings, TimeProvider timeProvider)
        : IPendingRequestStore
    {
        private readonly ConcurrentDictionary<Guid, PendingRequestRow> _rows = new();
        private readonly RequestOptions _requestOptions = settings.Value.Requests;

        public Task SaveAsync(ApprovalRequest request, string correlationToken, CancellationToken ct)
        {
            var row = PendingRequestMapper.ToRow(
                request, correlationToken, _requestOptions, timeProvider.GetUtcNow());

            _rows[row.RequestId] = row;

            return Task.CompletedTask;
        }

        public Task<bool> TryCompleteAsync(Guid requestId, Answer answer, CancellationToken ct)
        {
            if (!_rows.TryGetValue(requestId, out var current))
            {
                return Task.FromResult(false);
            }

            // First-writer-wins: only a row still in Pending may transition. TryUpdate's
            // comparison-snapshot guarantees the swap fails if another thread resolved it first.
            if (current.Status != PendingRequestStatus.Pending)
            {
                return Task.FromResult(false);
            }

            var resolved = Clone(current);
            PendingRequestMapper.ApplyAnswer(resolved, answer);

            var applied = _rows.TryUpdate(requestId, resolved, current);

            return Task.FromResult(applied);
        }

        public Task<ApprovalRequest> FindAsync(Guid requestId, CancellationToken ct)
        {
            return _rows.TryGetValue(requestId, out var row)
                ? Task.FromResult(PendingRequestMapper.ToRequest(row))
                : Task.FromResult<ApprovalRequest>(null);
        }

        public Task<IReadOnlyList<ApprovalRequest>> GetPendingAsync(CancellationToken ct)
        {
            IReadOnlyList<ApprovalRequest> pending = _rows.Values
                .Where(r => r.Status == PendingRequestStatus.Pending)
                .Select(PendingRequestMapper.ToRequest)
                .ToList();

            return Task.FromResult(pending);
        }

        public Task<PendingRequestRow> GetRowAsync(Guid requestId, CancellationToken ct)
        {
            return _rows.TryGetValue(requestId, out var row)
                ? Task.FromResult(Clone(row))
                : Task.FromResult<PendingRequestRow>(null);
        }

        public Task<IReadOnlyList<PendingRequestRow>> GetPendingRowsAsync(CancellationToken ct)
        {
            IReadOnlyList<PendingRequestRow> pending = _rows.Values
                .Where(r => r.Status == PendingRequestStatus.Pending)
                .Select(Clone)
                .ToList();

            return Task.FromResult(pending);
        }

        private static PendingRequestRow Clone(PendingRequestRow source)
        {
            return new PendingRequestRow
            {
                RequestId = source.RequestId,
                CorrelationToken = source.CorrelationToken,
                ChannelId = source.ChannelId,
                Payload = source.Payload,
                Status = source.Status,
                Deadline = source.Deadline,
                DefaultOnTimeout = source.DefaultOnTimeout,
                CreatedAtUtc = source.CreatedAtUtc,
                SelectedOptionId = source.SelectedOptionId,
                SelectedOptionLabel = source.SelectedOptionLabel,
                AnsweredAtUtc = source.AnsweredAtUtc,
                AnswerOutcome = source.AnswerOutcome,
            };
        }
    }
}
