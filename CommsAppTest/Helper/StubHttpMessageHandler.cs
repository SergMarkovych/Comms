using System.Collections.Concurrent;

namespace Comms.Tests.Helper
{
    public sealed class StubHttpMessageHandler(
        Func<HttpRequestMessage, int, CancellationToken, Task<HttpResponseMessage>> responder)
        : HttpMessageHandler
    {
        private int _callCount;

        public ConcurrentQueue<RecordedRequest> Received { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var index = Interlocked.Increment(ref _callCount) - 1;

            string body = null;
            if (request.Content != null)
            {
                body = await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            }

            Received.Enqueue(new RecordedRequest(request.Method, request.RequestUri, body));

            return await responder(request, index, cancellationToken).ConfigureAwait(false);
        }
    }

    public sealed record RecordedRequest(HttpMethod Method, Uri Uri, string Body);
}
