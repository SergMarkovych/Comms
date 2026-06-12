using Comms.App.Exceptions;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Comms.App.Middleware
{
    public sealed class GlobalExceptionHandler(
        ILogger<GlobalExceptionHandler> logger,
        IProblemDetailsService problemDetailsService,
        IHostEnvironment environment) : IExceptionHandler
    {
        public async ValueTask<bool> TryHandleAsync(
            HttpContext httpContext,
            Exception exception,
            CancellationToken cancellationToken)
        {
            var (status, title) = Map(exception, httpContext.RequestAborted.IsCancellationRequested);

            if (status == StatusCodes.Status504GatewayTimeout)
            {
                logger.LogWarning("Upstream timeout for trace {TraceId}", httpContext.TraceIdentifier);
            }
            else
            {
                logger.LogError(
                    exception,
                    "Unhandled exception for trace {TraceId}: {ExceptionType}",
                    httpContext.TraceIdentifier,
                    exception.GetType().Name);
            }

            httpContext.Response.StatusCode = status;

            var problemDetails = new ProblemDetails
            {
                Type = $"https://httpstatuses.io/{status}",
                Title = title,
                Status = status,
            };

            if (environment.IsDevelopment())
            {
                problemDetails.Detail = exception.Message;
                problemDetails.Extensions["stack"] = exception.StackTrace;
            }

            return await problemDetailsService.TryWriteAsync(new ProblemDetailsContext
            {
                HttpContext = httpContext,
                Exception = exception,
                ProblemDetails = problemDetails,
            });
        }

        private static (int Status, string Title) Map(Exception exception, bool clientAborted) => exception switch
        {
            UnknownChannelException => (StatusCodes.Status400BadRequest, "Bad Request"),

            // A genuine client abort is short-circuited by the framework before this handler runs, so a
            // cancellation arriving here with no request-abort signalled is an internal/upstream timeout
            // (e.g. an outbound HttpClient call), which is a gateway timeout, not a 500.
            OperationCanceledException when !clientAborted =>
                (StatusCodes.Status504GatewayTimeout, "Upstream timeout"),

            _ => (StatusCodes.Status500InternalServerError, "An unexpected error occurred."),
        };
    }
}
