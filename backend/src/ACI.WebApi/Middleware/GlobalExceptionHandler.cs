using System.Text.Json;
using ACI.Application.Common;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace ACI.WebApi.Middleware;

/// <summary>
/// Global exception handler that catches unhandled exceptions and returns standardized ProblemDetails responses.
/// </summary>
public sealed class GlobalExceptionHandler : IExceptionHandler
{
    private readonly ILogger<GlobalExceptionHandler> _logger;
    private readonly IHostEnvironment _environment;

    public GlobalExceptionHandler(ILogger<GlobalExceptionHandler> logger, IHostEnvironment environment)
    {
        _logger = logger;
        _environment = environment;
    }

    public async ValueTask<bool> TryHandleAsync(
        HttpContext httpContext,
        Exception exception,
        CancellationToken cancellationToken)
    {
        var (statusCode, title, detail) = MapException(exception);
        // The W3C trace id, which Application Insights shows as the Operation ID: the one the
        // response gives can be searched for there.
        var traceId = ACI.WebApi.Monitoring.TraceIds.Of(httpContext);

        _logger.LogError(
            exception,
            "Unhandled exception occurred. TraceId: {TraceId}, Path: {Path}, Method: {Method}, StatusCode: {StatusCode}",
            traceId,
            httpContext.Request.Path,
            httpContext.Request.Method,
            statusCode);

        var problemDetails = new ProblemDetails
        {
            Status = statusCode,
            Title = title,
            Detail = _environment.IsDevelopment() ? exception.Message : detail,
            Instance = httpContext.Request.Path,
            Type = GetProblemType(statusCode)
        };

        problemDetails.Extensions["traceId"] = traceId;
        // The code a client branches on to offer a reload, as for a service's own ".Changed.Conflict".
        if (exception is ConcurrencyConflictException or DbUpdateConcurrencyException)
            problemDetails.Extensions["errorCode"] = "Record.Changed.Conflict";
        
        if (_environment.IsDevelopment())
        {
            problemDetails.Extensions["exception"] = new
            {
                type = exception.GetType().Name,
                message = exception.Message,
                stackTrace = exception.StackTrace?.Split(Environment.NewLine)
            };
        }

        httpContext.Response.StatusCode = statusCode;
        httpContext.Response.ContentType = "application/problem+json";

        await httpContext.Response.WriteAsJsonAsync(problemDetails, cancellationToken);

        return true;
    }

    private static (int StatusCode, string Title, string Detail) MapException(Exception exception) => exception switch
    {
        UnauthorizedAccessException => (StatusCodes.Status403Forbidden, "Forbidden", "You are not authorized to perform this action"),
        // A lost race is an answer, not a fault: the other change stands and this one was not saved.
        ConcurrencyConflictException => (StatusCodes.Status409Conflict, "Conflict", "Someone else changed this at the same moment, so your change was not saved. Reload and try again."),
        // The same race where no repository put it into words: a lead, deal, contact or
        // company saved by someone else between this request reading it and writing it.
        DbUpdateConcurrencyException => (StatusCodes.Status409Conflict, "Conflict", "Someone else changed this at the same moment, so your change was not saved. Reload and try again."),
        // A database that does not answer: what Entity Framework makes of it, a lost connection (20 and up), or no answer in time (-2).
        // That is our fault, and it passes.
        InvalidOperationException { InnerException: System.Data.Common.DbException } or SqlException { Class: >= 20 } or SqlException { Number: -2 } =>
            (StatusCodes.Status503ServiceUnavailable, "Service Unavailable", "The database does not answer. Try again in a moment."),
        InvalidOperationException => (StatusCodes.Status400BadRequest, "Bad Request", "The request was invalid"),
        ArgumentException => (StatusCodes.Status400BadRequest, "Bad Request", "Invalid argument provided"),
        KeyNotFoundException => (StatusCodes.Status404NotFound, "Not Found", "The requested resource was not found"),
        OperationCanceledException => (StatusCodes.Status499ClientClosedRequest, "Request Cancelled", "The request was cancelled"),
        _ => (StatusCodes.Status500InternalServerError, "Server Error", "An unexpected error occurred")
    };

    private static string GetProblemType(int statusCode) => statusCode switch
    {
        400 => "https://tools.ietf.org/html/rfc7231#section-6.5.1",
        401 => "https://tools.ietf.org/html/rfc7235#section-3.1",
        403 => "https://tools.ietf.org/html/rfc7231#section-6.5.3",
        404 => "https://tools.ietf.org/html/rfc7231#section-6.5.4",
        409 => "https://tools.ietf.org/html/rfc7231#section-6.5.8",
        500 => "https://tools.ietf.org/html/rfc7231#section-6.6.1",
        503 => "https://tools.ietf.org/html/rfc7231#section-6.6.4",
        _ => "https://tools.ietf.org/html/rfc7231#section-6.6.1"
    };
}
