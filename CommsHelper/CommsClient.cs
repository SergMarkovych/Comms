using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Comms.Dto;
using Comms.Messages;
using Comms.Models;
using Microsoft.Extensions.Options;

namespace Comms.Helper
{
    public sealed class CommsClient(HttpClient httpClient, IOptions<CommsClientOptions> options) : ICommsClient
    {
        private readonly CommsClientOptions _options = options.Value;

        // The Comms service serializes enums as camelCase strings (its global JSON convention,
        // e.g. AnswerOutcome "answered"/"timedOut"). Default client options read enums as numbers
        // and throw on the string form, so the client must mirror the service's converter.
        private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
        {
            Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
        };

        public async Task NotifyAsync(NotifyMessage msg, CancellationToken ct)
        {
            var response = await httpClient
                .PostAsJsonAsync("api/comms/notify", msg, JsonOptions, ct)
                .ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
        }

        public Task<Result<int>> CreateTopicAsync(string runId, string name, CancellationToken ct) =>
            CreateTopicAsync(runId, name, channelId: null, ct);

        public async Task<Result<int>> CreateTopicAsync(string runId, string name, string channelId, CancellationToken ct)
        {
            var request = new CreateTopicRequest { RunId = runId, Name = name, ChannelId = channelId };

            var response = await httpClient
                .PostAsJsonAsync("api/comms/topics", request, JsonOptions, ct)
                .ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                return Result<int>.Fail("ERRCLT001", $"CreateTopic failed with status {(int)response.StatusCode}.");
            }

            var result = await response.Content
                .ReadFromJsonAsync<CreateTopicResult>(JsonOptions, ct)
                .ConfigureAwait(false);

            if (result == null)
            {
                return Result<int>.Fail("ERRCLT002", "CreateTopic returned no result body.");
            }

            return Result<int>.Ok(result.MessageThreadId);
        }

        public Task<Result> CloseTopicAsync(int messageThreadId, CancellationToken ct) =>
            CloseTopicAsync(messageThreadId, channelId: null, ct);

        public async Task<Result> CloseTopicAsync(int messageThreadId, string channelId, CancellationToken ct)
        {
            var channelQuery = string.IsNullOrEmpty(channelId)
                ? string.Empty
                : $"?channelId={Uri.EscapeDataString(channelId)}";
            var response = await httpClient
                .PostAsync(
                    new Uri($"api/comms/topics/{messageThreadId}/close{channelQuery}", UriKind.Relative),
                    content: null,
                    ct)
                .ConfigureAwait(false);

            return response.IsSuccessStatusCode
                ? Result.Ok()
                : Result.Fail("ERRCLT003", $"CloseTopic failed with status {(int)response.StatusCode}.");
        }

        public async Task<Answer> AskAsync(ApprovalRequest request, CancellationToken ct)
        {
            var createResponse = await httpClient
                .PostAsJsonAsync("api/comms/requests", request, JsonOptions, ct)
                .ConfigureAwait(false);
            createResponse.EnsureSuccessStatusCode();

            var created = await createResponse.Content
                .ReadFromJsonAsync<CreatedRequestDto>(JsonOptions, ct)
                .ConfigureAwait(false);

            if (created == null || created.RequestId == Guid.Empty)
            {
                throw new HttpRequestException("CreateRequest returned no request id.");
            }

            return await PollForAnswerAsync(created.RequestId, ct).ConfigureAwait(false);
        }

        // Single long-poll of the inbox. The server blocks up to PollWaitSeconds and returns 200+envelope
        // when messages are available, or 204 when the window elapses with nothing new. This method does NOT
        // loop or back off: the consumer drives the loop, feeding the returned NextCursor back as after.
        // On 204 the cursor is unknown to this call, so it echoes the caller's after as NextCursor so the
        // next poll resumes from the same position.
        public Task<InboxPollResult> PollInboxAsync(string after, CancellationToken ct) =>
            PollInboxAsync(after, channelId: null, ct);

        public async Task<InboxPollResult> PollInboxAsync(string after, string channelId, CancellationToken ct)
        {
            var channelQuery = channelId == null
                ? string.Empty
                : $"&channelId={Uri.EscapeDataString(channelId)}";
            var requestUri = new Uri(
                $"api/comms/inbox?after={Uri.EscapeDataString(after ?? string.Empty)}&wait={_options.PollWaitSeconds}{channelQuery}",
                UriKind.Relative);

            using var response = await httpClient.GetAsync(requestUri, ct).ConfigureAwait(false);

            if (response.StatusCode == HttpStatusCode.NoContent)
            {
                return new InboxPollResult
                {
                    Messages = [],
                    NextCursor = after ?? string.Empty,
                };
            }

            response.EnsureSuccessStatusCode();

            var result = await response.Content
                .ReadFromJsonAsync<InboxPollResult>(JsonOptions, ct)
                .ConfigureAwait(false);

            return result ?? new InboxPollResult
            {
                Messages = [],
                NextCursor = after ?? string.Empty,
            };
        }

        // Long-poll loop: each GET blocks server-side up to PollWaitSeconds and returns 200+Answer
        // once the request resolves (answered, or timed-out by the server's sweeper) or 204 to re-poll.
        // The server persists the outcome, so a dropped connection or transient 5xx is recoverable by
        // simply re-issuing the GET after a short backoff — no client-side state to lose. The loop ends
        // on the first 200, on ct cancellation, or when the absolute MaxTotalWait deadline is crossed
        // (guards against a permanently-unreachable server hanging the caller forever).
        private async Task<Answer> PollForAnswerAsync(Guid requestId, CancellationToken ct)
        {
            var requestUri = new Uri(
                $"api/comms/requests/{requestId}/answer?wait={_options.PollWaitSeconds}",
                UriKind.Relative);
            var stopwatch = Stopwatch.StartNew();

            while (true)
            {
                ct.ThrowIfCancellationRequested();

                if (stopwatch.Elapsed > _options.MaxTotalWait)
                {
                    throw new TimeoutException(
                        $"No answer for request {requestId} within {_options.MaxTotalWait}.");
                }

                HttpResponseMessage response;
                try
                {
                    response = await httpClient.GetAsync(requestUri, ct).ConfigureAwait(false);
                }
                catch (HttpRequestException) when (!ct.IsCancellationRequested)
                {
                    await BackoffAsync(ct).ConfigureAwait(false);
                    continue;
                }
                catch (TaskCanceledException) when (!ct.IsCancellationRequested)
                {
                    await BackoffAsync(ct).ConfigureAwait(false);
                    continue;
                }

                using (response)
                {
                    if (response.StatusCode == HttpStatusCode.NoContent)
                    {
                        continue;
                    }

                    if ((int)response.StatusCode >= 500)
                    {
                        await BackoffAsync(ct).ConfigureAwait(false);
                        continue;
                    }

                    response.EnsureSuccessStatusCode();

                    var answer = await response.Content
                        .ReadFromJsonAsync<Answer>(JsonOptions, ct)
                        .ConfigureAwait(false);

                    if (answer != null)
                    {
                        return answer;
                    }

                    await BackoffAsync(ct).ConfigureAwait(false);
                }
            }
        }

        private Task BackoffAsync(CancellationToken ct)
        {
            return Task.Delay(_options.RetryBackoff, ct);
        }
    }
}
