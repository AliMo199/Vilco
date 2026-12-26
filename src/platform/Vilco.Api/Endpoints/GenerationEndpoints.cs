using Microsoft.AspNetCore.Mvc;
using Vilco.Api.Http;
using Vilco.Application.Common;
using Vilco.Application.Generation;

namespace Vilco.Api.Endpoints;

public static class GenerationEndpoints
{
    public static void MapGeneration(this IEndpointRouteBuilder api)
    {
        var project = api.MapGroup("/projects/{projectId:guid}/generation-jobs")
            .WithTags("Generation")
            .RequireAuthorization();
        project.MapPost("/", async (
            Guid projectId,
            StartGenerationRequest input,
            [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey,
            GenerationService service,
            CancellationToken token) =>
        {
            var created = await service.StartAsync(projectId, input, idempotencyKey, token);
            return TypedResults.Accepted($"/api/v1/generation-jobs/{created.Id}", created);
        }).RequireRateLimiting(TrafficLimits.StartPolicy).WithName("StartGeneration");
        project.MapGet("/", async (
            Guid projectId,
            GenerationService service,
            CancellationToken token,
            int page = 1,
            int pageSize = 20) =>
            TypedResults.Ok(await service.ListAsync(projectId, page, pageSize, token))).WithName("ListGenerations");

        var single = api.MapGroup("/generation-jobs/{generationId:guid}").WithTags("Generation").RequireAuthorization();
        single.MapGet("/", async (Guid generationId, GenerationService service, CancellationToken token) =>
            TypedResults.Ok(await service.GetAsync(generationId, token))).WithName("GetGeneration");
        single.MapGet("/quality-report", async (Guid generationId, GenerationService service, CancellationToken token) =>
            TypedResults.Ok((await service.GetAsync(generationId, token)).Report)).WithName("GetQualityReport");
        single.MapPost("/cancel", async (Guid generationId, GenerationService service, CancellationToken token) =>
        {
            await service.CancelAsync(generationId, token);
            return TypedResults.NoContent();
        }).WithName("CancelGeneration");
        single.MapPost("/archive-link", async (Guid generationId, GenerationService service, CancellationToken token) =>
            TypedResults.Ok(await service.CreateArchiveLinkAsync(generationId, token))).WithName("CreateArchiveLink");
        single.MapPost("/captures/{captureId:guid}/link", async (
            Guid generationId,
            Guid captureId,
            GenerationService service,
            CancellationToken token) =>
            TypedResults.Ok(await service.CreateCaptureLinkAsync(generationId, captureId, ContentKind.Capture, token)))
            .WithName("CreateCaptureLink");
        single.MapPost("/captures/{captureId:guid}/difference-link", async (
            Guid generationId,
            Guid captureId,
            GenerationService service,
            CancellationToken token) =>
            TypedResults.Ok(await service.CreateCaptureLinkAsync(generationId, captureId, ContentKind.Difference, token)))
            .WithName("CreateDifferenceLink");
        single.MapPost("/repair", async (Guid generationId, GenerationService service, CancellationToken token) =>
        {
            var created = await service.StartRepairAsync(generationId, token);
            return TypedResults.Accepted($"/api/v1/generation-jobs/{created.Id}", created);
        }).RequireRateLimiting(TrafficLimits.StartPolicy).WithName("StartRepair");
    }
}
