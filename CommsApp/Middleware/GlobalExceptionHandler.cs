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
            logger.LogError(
                exception,
                "Unhandled exception for trace {TraceId}: {ExceptionType}",
                httpContext.TraceIdentifier,
                exception.GetType().Name);

            var (status, title) = Map(exception);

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

        private static (int Status, string Title) Map(Exception exception) => exception switch
        {
            UnknownChannelException => (StatusCodes.Status400BadRequest, "Bad Request"),
            _ => (StatusCodes.Status500InternalServerError, "An unexpected error occurred."),
        };
    }
}
