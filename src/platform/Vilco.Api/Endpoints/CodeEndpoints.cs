using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Vilco.Api.Http;
using Vilco.Application.Codebases;
using Vilco.Application.Common;

namespace Vilco.Api.Endpoints;

public static class CodeEndpoints
{
    private const long MultipartOverheadBytes = 64 * 1024;

    public static void MapCode(this IEndpointRouteBuilder api)
    {
        var project = api.MapGroup("/projects/{projectId:guid}/code").WithTags("Code").RequireAuthorization();
        project.MapGet("/", async (Guid projectId, CodebaseService service, CancellationToken token) =>
            TypedResults.Ok(await service.GetAsync(projectId, token))).WithName("GetCode");
        project.MapPost("/", UploadAsync)
            .Accepts<IFormFile>("multipart/form-data")
            .Produces<CodeVersionDto>(StatusCodes.Status202Accepted)
            .RequireRateLimiting(TrafficLimits.StartPolicy)
            .WithName("UploadCode");
        project.MapPost("/versions/{versionId:guid}/download-link", async (
            Guid projectId,
            Guid versionId,
            CodebaseService service,
            CancellationToken token) =>
            TypedResults.Ok(await service.CreateArchiveLinkAsync(projectId, versionId, token))).WithName("CreateCodeLink");
        project.MapPost("/changes", async (
            Guid projectId,
            StartCodeChangeRequest input,
            [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey,
            CodebaseService service,
            CancellationToken token) =>
        {
            var change = await service.StartChangeAsync(projectId, input, idempotencyKey, token);
            return TypedResults.Accepted($"/api/v1/code-changes/{change.Id}", change);
        }).RequireRateLimiting(TrafficLimits.StartPolicy).WithName("StartCodeChange");

        var single = api.MapGroup("/code-changes/{changeId:guid}").WithTags("Code").RequireAuthorization();
        single.MapGet("/", async (Guid changeId, CodebaseService service, CancellationToken token) =>
            TypedResults.Ok(await service.GetChangeAsync(changeId, token))).WithName("GetCodeChange");
        single.MapPost("/accept", async (Guid changeId, CodebaseService service, CancellationToken token) =>
            TypedResults.Ok(await service.AcceptAsync(changeId, token))).WithName("AcceptCodeChange");
        single.MapPost("/discard", async (Guid changeId, CodebaseService service, CancellationToken token) =>
        {
            await service.DiscardAsync(changeId, token);
            return TypedResults.NoContent();
        }).WithName("DiscardCodeChange");
        single.MapPost("/cancel", async (Guid changeId, CodebaseService service, CancellationToken token) =>
        {
            await service.CancelAsync(changeId, token);
            return TypedResults.NoContent();
        }).WithName("CancelCodeChange");
        single.MapPost("/patch-link", async (Guid changeId, CodebaseService service, CancellationToken token) =>
            TypedResults.Ok(await service.CreatePatchLinkAsync(changeId, token))).WithName("CreatePatchLink");
    }

    // Reads the form by hand so that access is checked before any of the body is buffered.
    private static async Task<IResult> UploadAsync(
        Guid projectId,
        HttpRequest request,
        CodebaseService service,
        CodeLimits limits,
        CancellationToken cancellationToken)
    {
        var project = await service.AuthorizeUploadAsync(projectId, cancellationToken);
        if (!request.HasFormContentType)
        {
            throw new RequestInvalidException("file", "Send one file as multipart/form-data.");
        }

        var maxBody = limits.MaxArchiveBytes + MultipartOverheadBytes;
        if (request.ContentLength > maxBody)
        {
            throw new UploadRejectedException(
                "file_too_large",
                $"Archives can be at most {limits.MaxArchiveBytes / (1024 * 1024)} MB. Leave out node_modules and built files.",
                tooLarge: true);
        }

        if (request.HttpContext.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } bodySize)
        {
            bodySize.MaxRequestBodySize = maxBody;
        }

        var form = await request.ReadFormAsync(
            new FormOptions { MultipartBodyLengthLimit = maxBody, ValueCountLimit = 8 },
            cancellationToken);
        if (form.Files is not [{ Length: > 0 } file])
        {
            throw new RequestInvalidException("file", "Send exactly one non-empty file.");
        }

        var content = new MemoryStream();
        await file.CopyToAsync(content, cancellationToken);
        var version = await service.UploadAsync(project, file.FileName, content.ToArray(), cancellationToken);
        return TypedResults.Accepted($"/api/v1/projects/{projectId}/code", version);
    }
}
