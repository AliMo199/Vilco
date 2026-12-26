using App.Application.Common;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace App.Api.Http;

/// <summary>Turns known failures into Problem Details. Unknown failures never disclose their message.</summary>
public sealed partial class ErrorHandler(IProblemDetailsService problems, ILogger<ErrorHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(
        HttpContext context,
        Exception exception,
        CancellationToken cancellationToken)
    {
        var problem = exception switch
        {
            InvalidInputException invalid => new HttpValidationProblemDetails(invalid.Errors.ToDictionary())
            {
                Status = StatusCodes.Status400BadRequest,
                Detail = invalid.Message,
            },
            RecordNotFoundException => Describe(StatusCodes.Status404NotFound, exception.Message),
            RecordChangedException or DbUpdateConcurrencyException =>
                Describe(StatusCodes.Status409Conflict, new RecordChangedException().Message),
            BadHttpRequestException bad => Describe(bad.StatusCode, "The request could not be read."),
            _ => Describe(StatusCodes.Status500InternalServerError, "Something went wrong."),
        };
        if (problem.Status == StatusCodes.Status500InternalServerError)
        {
            LogUnhandled(exception);
        }

        context.Response.StatusCode = problem.Status!.Value;
        return await problems.TryWriteAsync(new ProblemDetailsContext { HttpContext = context, ProblemDetails = problem });
    }

    private static ProblemDetails Describe(int status, string detail) => new() { Status = status, Detail = detail };

    [LoggerMessage(Level = LogLevel.Error, Message = "Unhandled request failure")]
    private partial void LogUnhandled(Exception exception);
}
