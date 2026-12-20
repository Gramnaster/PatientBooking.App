using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace PatientBooking.Api.Handlers;

[System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1812", Justification = "Activated by DI via AddExceptionHandler<T>.")]
internal sealed class GlobalExceptionHandler(
    IProblemDetailsService problemDetailsService,
    ILogger<GlobalExceptionHandler> logger
) : IExceptionHandler
{
    private const string ConcurrencyConflictCode = "database.concurrency-conflict";

    public ValueTask<bool> TryHandleAsync(
        HttpContext httpContext,
        Exception exception,
        CancellationToken cancellationToken
    )
    {
        string requestPath = httpContext.Request.Path.Value ?? string.Empty;

        if (FindConcurrencyConflict(exception) is { } conflict)
        {
            logger.DatabaseConcurrencyConflict(conflict.GetType().Name, requestPath);

            httpContext.Response.StatusCode = StatusCodes.Status409Conflict;

            return problemDetailsService.TryWriteAsync(new ProblemDetailsContext
            {
                HttpContext = httpContext,
                Exception = exception,
                ProblemDetails = new ProblemDetails
                {
                    Status = StatusCodes.Status409Conflict,
                    Title = "The request conflicted with a concurrent change",
                    Detail = "The data changed while the request was processed. Retry the request.",
                    Extensions = { ["code"] = ConcurrencyConflictCode },
                },
            });
        }

        logger.UnhandledException(exception, requestPath);

        httpContext.Response.StatusCode = StatusCodes.Status500InternalServerError;

        return problemDetailsService.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            Exception = exception,
            ProblemDetails = new ProblemDetails
            {
                Status = StatusCodes.Status500InternalServerError,
                Title = "An unexpected error occurred",
            },
        });
    }

    // SaveChanges wraps provider errors in DbUpdateException, so walk the whole InnerException chain.
    private static Exception? FindConcurrencyConflict(Exception exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            switch (current)
            {
                case DbUpdateConcurrencyException:
                case PostgresException { SqlState: PostgresErrorCodes.SerializationFailure }:
                case PostgresException { SqlState: PostgresErrorCodes.DeadlockDetected }:
                    return current;
            }
        }

        return null;
    }
}
