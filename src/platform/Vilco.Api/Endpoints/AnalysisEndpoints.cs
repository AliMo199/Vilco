using Microsoft.AspNetCore.Mvc;
using Vilco.Api.Http;
using Vilco.Application.Ai;
using Vilco.Application.Analysis;

namespace Vilco.Api.Endpoints;

public static class AnalysisEndpoints
{
    public static void MapAnalysis(this IEndpointRouteBuilder api)
    {
        var ai = api.MapGroup("/organizations/{organizationId:guid}/ai-connection").WithTags("AI").RequireAuthorization();
        ai.MapGet("/", async (Guid organizationId, AiConnectionService service, CancellationToken token) =>
            TypedResults.Ok(await service.GetAsync(organizationId, token))).WithName("GetAiConnection");
        ai.MapPut("/", async (
            Guid organizationId,
            AiConnectionRequest input,
            AiConnectionService service,
            CancellationToken token) =>
            TypedResults.Ok(await service.SaveAsync(organizationId, input, token))).WithName("SaveAiConnection");
        ai.MapDelete("/", async (Guid organizationId, AiConnectionService service, CancellationToken token) =>
        {
            await service.RemoveAsync(organizationId, token);
            return TypedResults.NoContent();
        }).WithName("RemoveAiConnection");
        ai.MapPost("/models", async (
            Guid organizationId,
            AiConnectionRequest input,
            AiConnectionService service,
            CancellationToken token) =>
            TypedResults.Ok(await service.ListModelsAsync(organizationId, input, token)))
            .RequireRateLimiting(TrafficLimits.StartPolicy).WithName("ListAiModels");
        ai.MapPost("/test", async (Guid organizationId, AiConnectionService service, CancellationToken token) =>
            TypedResults.Ok(await service.TestAsync(organizationId, token)))
            .RequireRateLimiting(TrafficLimits.StartPolicy).WithName("TestAiConnection");

        api.MapGet("/projects/{projectId:guid}/analysis-options", async (
            Guid projectId,
            AnalysisService service,
            CancellationToken token) =>
            TypedResults.Ok(await service.GetOptionsAsync(projectId, token)))
            .WithTags("Analysis").RequireAuthorization().WithName("GetAnalysisOptions");

        var group = api.MapGroup("/projects/{projectId:guid}/analysis").WithTags("Analysis").RequireAuthorization();
        group.MapPost("/", async (
            Guid projectId,
            StartAnalysisRequest input,
            [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey,
            AnalysisService service,
            CancellationToken token) =>
        {
            var run = await service.StartAsync(projectId, input, idempotencyKey, token);
            return TypedResults.Accepted($"/api/v1/projects/{projectId}/analysis/{run.Id}", run);
        }).RequireRateLimiting(TrafficLimits.StartPolicy).WithName("StartAnalysis");
        group.MapGet("/", async (
            Guid projectId,
            AnalysisService service,
            CancellationToken token,
            int page = 1,
            int pageSize = 20) =>
            TypedResults.Ok(await service.ListAsync(projectId, page, pageSize, token))).WithName("ListAnalyses");
        group.MapGet("/{runId:guid}", async (
            Guid projectId,
            Guid runId,
            AnalysisService service,
            CancellationToken token) =>
            TypedResults.Ok(await service.GetAsync(projectId, runId, token))).WithName("GetAnalysis");
        group.MapPost("/{runId:guid}/cancel", async (
            Guid projectId,
            Guid runId,
            AnalysisService service,
            CancellationToken token) =>
        {
            await service.CancelAsync(projectId, runId, token);
            return TypedResults.NoContent();
        }).WithName("CancelAnalysis");
        group.MapPut("/{runId:guid}/tokens/{tokenId:guid}", async (
            Guid projectId,
            Guid runId,
            Guid tokenId,
            ReviewTokenRequest input,
            AnalysisService service,
            CancellationToken token) =>
        {
            await service.ReviewTokenAsync(projectId, runId, tokenId, input, token);
            return TypedResults.NoContent();
        }).WithName("ReviewDesignToken");
        group.MapPut("/{runId:guid}/links/{linkId:guid}", async (
            Guid projectId,
            Guid runId,
            Guid linkId,
            ReviewLinkRequest input,
            AnalysisService service,
            CancellationToken token) =>
        {
            await service.ReviewLinkAsync(projectId, runId, linkId, input, token);
            return TypedResults.NoContent();
        }).WithName("ReviewScreenLink");

        MapScreens(group.MapGroup("/{runId:guid}/screens/{screenId:guid}"));
    }

    private static void MapScreens(RouteGroupBuilder screens)
    {
        screens.MapGet("/", async (
            Guid projectId,
            Guid runId,
            Guid screenId,
            AnalysisService service,
            CancellationToken token) =>
            TypedResults.Ok(await service.GetScreenAsync(projectId, runId, screenId, token))).WithName("GetScreen");
        screens.MapPut("/", async (
            Guid projectId,
            Guid runId,
            Guid screenId,
            ReviewScreenRequest input,
            AnalysisService service,
            CancellationToken token) =>
        {
            await service.ReviewScreenAsync(projectId, runId, screenId, input, token);
            return TypedResults.NoContent();
        }).WithName("ReviewScreen");
        screens.MapPost("/accept-remaining", async (
            Guid projectId,
            Guid runId,
            Guid screenId,
            AnalysisService service,
            CancellationToken token) =>
        {
            await service.AcceptRemainingAsync(projectId, runId, screenId, token);
            return TypedResults.NoContent();
        }).WithName("AcceptRemainingElements");
        screens.MapPost("/elements", async (
            Guid projectId,
            Guid runId,
            Guid screenId,
            ElementRequest input,
            AnalysisService service,
            CancellationToken token) =>
        {
            var created = await service.AddElementAsync(projectId, runId, screenId, input, token);
            return TypedResults.Created((string?)null, created);
        }).WithName("AddElement");
        screens.MapPut("/elements/{elementId:guid}", async (
            Guid projectId,
            Guid runId,
            Guid screenId,
            Guid elementId,
            ElementRequest input,
            AnalysisService service,
            CancellationToken token) =>
            TypedResults.Ok(await service.ReviewElementAsync(projectId, runId, screenId, elementId, input, token)))
            .WithName("ReviewElement");
    }
}
