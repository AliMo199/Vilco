using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Vilco.Application.Common;
using Vilco.Application.Usage;
using Vilco.Domain.Common;
using Vilco.Infrastructure.Identity;
using Vilco.Infrastructure.Observability;

namespace Vilco.Api.Http;

/// <summary>Maps known failures to Problem Details. Unknown failures never disclose their message.</summary>
public sealed partial class FailureHandler(IProblemDetailsService problems, ILogger<FailureHandler> logger)
    : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(
        HttpContext context,
        Exception exception,
        CancellationToken cancellationToken)
    {
        if (context.RequestAborted.IsCancellationRequested)
        {
            context.Response.StatusCode = StatusCodes.Status499ClientClosedRequest;
            return true;
        }

        var (status, code, detail) = Describe(exception);
        if (status == StatusCodes.Status500InternalServerError)
        {
            LogUnhandled(exception);
        }
        else if (exception is QuotaExceededException exceeded)
        {
            Telemetry.QuotaRejected(exceeded.Quota);
        }

        ProblemDetails problem = exception is RequestInvalidException invalid
            ? new HttpValidationProblemDetails(new Dictionary<string, string[]> { [invalid.Field] = [invalid.Message] })
            : new ProblemDetails();
        problem.Status = status;
        problem.Detail = detail;
        problem.Extensions["code"] = code;
        context.Response.StatusCode = status;
        return await problems.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = context,
            ProblemDetails = problem,
        });
    }

    private static (int Status, string Code, string Detail) Describe(Exception exception) => exception switch
    {
        ResourceNotFoundException failure => (StatusCodes.Status404NotFound, failure.Code, failure.Message),
        AccessDeniedException failure => (StatusCodes.Status403Forbidden, failure.Code, failure.Message),
        InvalidCredentialsException failure => (StatusCodes.Status401Unauthorized, failure.Code, failure.Message),
        RequestInvalidException failure => (StatusCodes.Status400BadRequest, failure.Code, failure.Message),
        UploadRejectedException { TooLarge: true } failure =>
            (StatusCodes.Status413PayloadTooLarge, failure.Code, failure.Message),
        UploadRejectedException failure =>
            (StatusCodes.Status415UnsupportedMediaType, failure.Code, failure.Message),
        QuotaExceededException failure => (StatusCodes.Status409Conflict, failure.Code, failure.Message),
        ConflictException failure => (StatusCodes.Status409Conflict, failure.Code, failure.Message),
        DomainRuleException { Code: "role_not_permitted" } failure =>
            (StatusCodes.Status403Forbidden, failure.Code, failure.Message),
        DomainRuleException { Code: "member_not_found" } failure =>
            (StatusCodes.Status404NotFound, failure.Code, failure.Message),
        DomainRuleException failure => (StatusCodes.Status409Conflict, failure.Code, failure.Message),
        // Two people created the same thing at the same moment, and a unique index refused the second.
        DbUpdateException { InnerException: SqlException { Number: 2601 or 2627 } } =>
            (StatusCodes.Status409Conflict, "stale_version", "Someone else changed this. Reload and try again."),
        DbUpdateConcurrencyException =>
            (StatusCodes.Status409Conflict, "stale_version", "Someone else changed this. Reload and try again."),
        BadHttpRequestException { StatusCode: StatusCodes.Status413PayloadTooLarge } =>
            (StatusCodes.Status413PayloadTooLarge, "file_too_large", "The request is too large."),
        BadHttpRequestException failure =>
            (failure.StatusCode, "malformed_request", "The request could not be read."),
        InvalidDataException =>
            (StatusCodes.Status400BadRequest, "malformed_request", "The request could not be read."),
        _ => (StatusCodes.Status500InternalServerError, "unexpected_error", "Something went wrong on our side."),
    };

    [LoggerMessage(Level = LogLevel.Error, Message = "Unhandled request failure")]
    private partial void LogUnhandled(Exception exception);
}
