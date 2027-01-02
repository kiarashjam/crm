using ACI.Application.Common;
using Microsoft.AspNetCore.Mvc;

namespace ACI.WebApi.Extensions;

/// <summary>
/// Extension methods to convert Result types to ActionResult responses.
/// </summary>
public static class ResultExtensions
{
    /// <summary>
    /// Converts a Result to an appropriate ActionResult.
    /// </summary>
    public static ActionResult ToActionResult(this Result result)
    {
        if (result.IsSuccess)
            return new OkResult();

        return ToProblemDetails(result.Error);
    }

    /// <summary>
    /// Converts a Result&lt;T&gt; to an appropriate ActionResult.
    /// </summary>
    public static ActionResult<T> ToActionResult<T>(this Result<T> result)
    {
        if (result.IsSuccess)
            return new OkObjectResult(result.Value);

        return ToProblemDetails(result.Error);
    }

    /// <summary>
    /// Converts a Result&lt;T&gt; to an appropriate ActionResult, returning 201 Created on success.
    /// </summary>
    public static ActionResult<T> ToCreatedResult<T>(this Result<T> result, string actionName, object? routeValues = null)
    {
        if (result.IsSuccess)
            return new CreatedAtActionResult(actionName, null, routeValues, result.Value);

        return ToProblemDetails(result.Error);
    }

    /// <summary>
    /// Converts a Result to NoContent (204) on success.
    /// </summary>
    public static ActionResult ToNoContentResult(this Result result)
    {
        if (result.IsSuccess)
            return new NoContentResult();

        return ToProblemDetails(result.Error);
    }

    /// <summary>
    /// Converts an Error to a ProblemDetails ObjectResult.
    /// </summary>
    /// <summary>
    /// The error as a ProblemDetails response.
    /// </summary>
    /// <remarks>
    /// Public because an endpoint that returns something other than JSON — a file
    /// download, say — cannot use <c>ToActionResult</c>, whose generic parameter is
    /// the success type. Its failure branch still has to look identical to every
    /// other endpoint's, so it comes through here rather than being hand-rolled.
    /// </remarks>
    public static ObjectResult ToProblemResult(this Error error) => ToProblemDetails(error);

    private static ObjectResult ToProblemDetails(Error error)
    {
        var statusCode = GetStatusCode(error.Code);
        
        var problemDetails = new ProblemDetails
        {
            Status = statusCode,
            Title = GetTitle(statusCode),
            Detail = error.Description,
            Type = GetProblemType(statusCode)
        };

        problemDetails.Extensions["errorCode"] = error.Code;
        if (error.Code.StartsWith(DomainErrors.AssistantDoor.Prefix, StringComparison.Ordinal))
            problemDetails.Extensions["errorType"] = error.Code[DomainErrors.AssistantDoor.Prefix.Length..];

        return new ObjectResult(problemDetails)
        {
            StatusCode = statusCode,
            ContentTypes = { "application/problem+json" }
        };
    }

    /// <summary>
    /// Maps error codes to HTTP status codes.
    /// </summary>
    private static int GetStatusCode(string errorCode) => errorCode switch
    {
        // Not Found errors
        var code when code.EndsWith(".NotFound") => StatusCodes.Status404NotFound,

        // A member's role does not let them (DomainErrors.Permission)
        var code when code.StartsWith("Permission.") => StatusCodes.Status403Forbidden,

        // The workspace has turned that module off (DomainErrors.Modules.Off)
        DomainErrors.Modules.OffCode => StatusCodes.Status403Forbidden,

        // The member portal: closed by the club, something a member may not do themselves,
        // and too many sign-in links asked for one address (DomainErrors.Portal).
        DomainErrors.Portal.OffCode => StatusCodes.Status403Forbidden,
        var code when code.StartsWith(DomainErrors.Portal.NotAllowedCode, StringComparison.Ordinal) => StatusCodes.Status403Forbidden,
        DomainErrors.Portal.TooManyLinksCode => StatusCodes.Status429TooManyRequests,

        // The door for Claude, each status as its contract gives it (DomainErrors.AssistantDoor).
        DomainErrors.AssistantDoor.InvalidCode => StatusCodes.Status400BadRequest,
        DomainErrors.AssistantDoor.UnknownChoiceCode => StatusCodes.Status400BadRequest,
        DomainErrors.AssistantDoor.NotFoundCode => StatusCodes.Status404NotFound,
        DomainErrors.AssistantDoor.ConnectionEndedCode => StatusCodes.Status401Unauthorized,
        var code when code.StartsWith(DomainErrors.AssistantDoor.Prefix, StringComparison.Ordinal) => StatusCodes.Status403Forbidden,

        // What calls to the language model may cost: the month's allowance used up, or a
        // workspace asking too much at once (DomainErrors.Ai).
        DomainErrors.Ai.MonthlyLimitCode => StatusCodes.Status429TooManyRequests,
        DomainErrors.Ai.BusyCode => StatusCodes.Status429TooManyRequests,
        
        // Unauthorized/Authentication errors
        "Auth.InvalidCredentials" => StatusCodes.Status401Unauthorized,
        "Auth.EmailNotFound" => StatusCodes.Status401Unauthorized,
        "Auth.InvalidTwoFactorCode" => StatusCodes.Status401Unauthorized,
        "Auth.AccountLocked" => StatusCodes.Status429TooManyRequests,
        "Auth.TooManyVerificationEmails" => StatusCodes.Status429TooManyRequests,
        "Auth.EmailNotVerified" => StatusCodes.Status403Forbidden,
        "Auth.InvalidResetToken" => StatusCodes.Status400BadRequest,
        // A passkey sign-in refused, like a wrong password (only anonymous endpoints answer these).
        "Passkeys.NotRecognised" => StatusCodes.Status401Unauthorized,
        "Passkeys.CounterWentBack" => StatusCodes.Status401Unauthorized,
        // A workspace that requires single sign-on, refusing a session that began another way.
        DomainErrors.Sso.RequiredCode => StatusCodes.Status403Forbidden,
        "General.Unauthorized" => StatusCodes.Status401Unauthorized,
        
        // Forbidden errors
        var code when code.Contains("NotOwner") => StatusCodes.Status403Forbidden,
        var code when code.Contains("NotMember") => StatusCodes.Status403Forbidden,
        var code when code.Contains("CannotRemove") => StatusCodes.Status403Forbidden,
        var code when code.Contains("CannotChange") => StatusCodes.Status403Forbidden,
        var code when code.Contains("CannotAssign") => StatusCodes.Status403Forbidden,
        "General.Forbidden" => StatusCodes.Status403Forbidden,
        "Template.NotOwned" => StatusCodes.Status403Forbidden,
        "Template.CannotModifySystem" => StatusCodes.Status403Forbidden,
        
        // Conflict errors
        var code when code.Contains("Duplicate") => StatusCodes.Status409Conflict,
        var code when code.Contains("AlreadyExists") => StatusCodes.Status409Conflict,
        var code when code.Contains("AlreadyMember") => StatusCodes.Status409Conflict,
        var code when code.Contains("AlreadyConverted") => StatusCodes.Status409Conflict,
        // The lead is not where the request needs it to be: not yet signed and paid, or not converted.
        "Lead.NotReadyToConvert" => StatusCodes.Status409Conflict,
        "Lead.NotConverted" => StatusCodes.Status409Conflict,
        var code when code.Contains("AlreadyAccepted") => StatusCodes.Status409Conflict,
        var code when code.Contains("AlreadyArchived") => StatusCodes.Status409Conflict,
        var code when code.Contains("AlreadyPending") => StatusCodes.Status409Conflict,
        var code when code.Contains("AlreadyProcessed") => StatusCodes.Status409Conflict,
        "Error.Conflict" => StatusCodes.Status409Conflict,
        // A record that moved on: changed by someone else meanwhile, or already closed.
        var code when code.EndsWith(".Conflict") => StatusCodes.Status409Conflict,
        
        // A dependency that is missing or did not answer — not the caller's fault
        var code when code.EndsWith(".NotConfigured") => StatusCodes.Status503ServiceUnavailable,
        var code when code.EndsWith(".SendFailed") => StatusCodes.Status502BadGateway,
        var code when code.EndsWith(".ModelFailed") => StatusCodes.Status502BadGateway,

        // Bad Request errors (default for validation/business rule violations)
        _ => StatusCodes.Status400BadRequest
    };

    private static string GetTitle(int statusCode) => statusCode switch
    {
        400 => "Bad Request",
        401 => "Unauthorized",
        403 => "Forbidden",
        404 => "Not Found",
        409 => "Conflict",
        429 => "Too Many Requests",
        500 => "Server Error",
        502 => "Bad Gateway",
        503 => "Service Unavailable",
        _ => "Error"
    };

    private static string GetProblemType(int statusCode) => statusCode switch
    {
        400 => "https://tools.ietf.org/html/rfc7231#section-6.5.1",
        401 => "https://tools.ietf.org/html/rfc7235#section-3.1",
        403 => "https://tools.ietf.org/html/rfc7231#section-6.5.3",
        404 => "https://tools.ietf.org/html/rfc7231#section-6.5.4",
        409 => "https://tools.ietf.org/html/rfc7231#section-6.5.8",
        500 => "https://tools.ietf.org/html/rfc7231#section-6.6.1",
        _ => "https://tools.ietf.org/html/rfc7231#section-6.6.1"
    };
}
