using Comms.App.Abstractions;
using Comms.Models;
using Comms.Types.Configurations;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Comms.App.Data.Requests
{
    public class SqlitePendingRequestStore(
        PendingRequestContext context,
        IOptions<CommsSettings> settings,
        TimeProvider timeProvider) : IPendingRequestStore
    {
        private readonly RequestOptions _requestOptions = settings.Value.Requests;

        public async Task SaveAsync(ApprovalRequest request, string correlationToken, CancellationToken ct)
        {
            var row = PendingRequestMapper.ToRow(
                request, correlationToken, _requestOptions, timeProvider.GetUtcNow());

            context.PendingRequests.Add(row);
            await context.SaveChangesAsync(ct).ConfigureAwait(false);
        }

        public async Task<bool> TryCompleteAsync(Guid requestId, Answer answer, CancellationToken ct)
        {
            var status = answer.Outcome == AnswerOutcome.TimedOut
                ? PendingRequestStatus.TimedOut
                : PendingRequestStatus.Answered;
            var outcome = answer.Outcome.ToString();
            var optionId = answer.SelectedOption?.Id;
            var optionLabel = answer.SelectedOption?.Label;
            var answeredAtUtc = answer.AnsweredAtUtc;

            // First-writer-wins compare-and-set: the WHERE clause filters on Status == Pending,
            // so the conditional UPDATE is atomic at the database. A late/duplicate attempt on an
            // already-resolved row matches zero rows and returns 0 (not applied).
            var affected = await context.PendingRequests
                .Where(r => r.RequestId == requestId && r.Status == PendingRequestStatus.Pending)
                .ExecuteUpdateAsync(
                    setters => setters
                        .SetProperty(r => r.Status, status)
                        .SetProperty(r => r.AnswerOutcome, outcome)
                        .SetProperty(r => r.SelectedOptionId, optionId)
                        .SetProperty(r => r.SelectedOptionLabel, optionLabel)
                        .SetProperty(r => r.AnsweredAtUtc, answeredAtUtc),
                    ct)
                .ConfigureAwait(false);

            return affected > 0;
        }

        public async Task<ApprovalRequest> FindAsync(Guid requestId, CancellationToken ct)
        {
            var row = await context.PendingRequests
                .AsNoTracking()
                .FirstOrDefaultAsync(r => r.RequestId == requestId, ct)
                .ConfigureAwait(false);

            return row == null ? null : PendingRequestMapper.ToRequest(row);
        }

        public async Task<IReadOnlyList<ApprovalRequest>> GetPendingAsync(CancellationToken ct)
        {
            var rows = await context.PendingRequests
                .AsNoTracking()
                .Where(r => r.Status == PendingRequestStatus.Pending)
                .ToListAsync(ct)
                .ConfigureAwait(false);

            return rows.Select(PendingRequestMapper.ToRequest).ToList();
        }

        public async Task<PendingRequestRow> GetRowAsync(Guid requestId, CancellationToken ct)
        {
            return await context.PendingRequests
                .AsNoTracking()
                .FirstOrDefaultAsync(r => r.RequestId == requestId, ct)
                .ConfigureAwait(false);
        }

        public async Task<IReadOnlyList<PendingRequestRow>> GetPendingRowsAsync(CancellationToken ct)
        {
            return await context.PendingRequests
                .AsNoTracking()
                .Where(r => r.Status == PendingRequestStatus.Pending)
                .ToListAsync(ct)
                .ConfigureAwait(false);
        }
    }
}
