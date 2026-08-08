using System.Net;
using System.Text.Json;
using TestTracking.Application.Commands;

namespace TestTracking.Web.Middleware;

public sealed class ExceptionProblemDetailsMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ILogger<ExceptionProblemDetailsMiddleware> _logger;

    public ExceptionProblemDetailsMiddleware(RequestDelegate next, ILogger<ExceptionProblemDetailsMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await _next(context).ConfigureAwait(false);
        }
        catch (Exception exception) when (WriteProblem(context, exception))
        {
            // The response is written by WriteProblem.  Deliberately do not expose
            // exception details or stack traces to the caller.
        }
    }

    private bool WriteProblem(HttpContext context, Exception exception)
    {
        var (status, title) = exception switch
        {
            InvalidCommandException or ArgumentException or InvalidOperationException => (StatusCodes.Status400BadRequest, "Validation failed"),
            KeyNotFoundException => (StatusCodes.Status404NotFound, "Resource not found"),
            ApplicationConcurrencyException => (StatusCodes.Status409Conflict, "Concurrency conflict"),
            UnauthorizedAccessException => (StatusCodes.Status403Forbidden, "Forbidden"),
            _ => (StatusCodes.Status500InternalServerError, "An unexpected error occurred"),
        };
        if (status >= (int)HttpStatusCode.InternalServerError)
        {
            _logger.LogError(exception, "Unhandled API exception for {Path}", context.Request.Path);
        }

        context.Response.StatusCode = status;
        context.Response.ContentType = "application/problem+json";
        var payload = JsonSerializer.Serialize(new
        {
            type = "about:blank",
            title,
            status,
            traceId = context.TraceIdentifier,
        });
        context.Response.WriteAsync(payload).GetAwaiter().GetResult();
        return true;
    }
}
