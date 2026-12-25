using Vilco.Application.Blueprints;
using Vilco.Application.Requirements;

namespace Vilco.Api.Endpoints;

public static class BlueprintEndpoints
{
    public static void MapRequirements(this IEndpointRouteBuilder api)
    {
        var questions = api.MapGroup("/projects/{projectId:guid}/questions").WithTags("Requirements").RequireAuthorization();
        questions.MapGet("/", async (Guid projectId, RequirementService service, CancellationToken token) =>
            TypedResults.Ok(await service.ListQuestionsAsync(projectId, token))).WithName("ListQuestions");
        questions.MapPost("/refresh", async (Guid projectId, RequirementService service, CancellationToken token) =>
            TypedResults.Ok(await service.RefreshQuestionsAsync(projectId, token))).WithName("RefreshQuestions");
        questions.MapPut("/{questionId:guid}/answer", async (
            Guid projectId,
            Guid questionId,
            AnswerRequest input,
            RequirementService service,
            CancellationToken token) =>
            TypedResults.Ok(await service.AnswerAsync(projectId, questionId, input, token))).WithName("AnswerQuestion");

        var requirements = api.MapGroup("/projects/{projectId:guid}/requirements")
            .WithTags("Requirements")
            .RequireAuthorization();
        requirements.MapGet("/", async (Guid projectId, RequirementService service, CancellationToken token) =>
            TypedResults.Ok(await service.ListAsync(projectId, token))).WithName("ListRequirements");
        requirements.MapPost("/", async (
            Guid projectId,
            RequirementRequest input,
            RequirementService service,
            CancellationToken token) =>
            TypedResults.Created((string?)null, await service.AddAsync(projectId, input, token))).WithName("AddRequirement");
        requirements.MapPut("/{requirementId:guid}", async (
            Guid projectId,
            Guid requirementId,
            RequirementRequest input,
            RequirementService service,
            CancellationToken token) =>
            TypedResults.Ok(await service.UpdateAsync(projectId, requirementId, input, token)))
            .WithName("UpdateRequirement");
        requirements.MapGet("/{requirementId:guid}/history", async (
            Guid projectId,
            Guid requirementId,
            RequirementService service,
            CancellationToken token) =>
            TypedResults.Ok(await service.ListHistoryAsync(projectId, requirementId, token)))
            .WithName("ListRequirementHistory");
    }

    public static void MapBlueprints(this IEndpointRouteBuilder api)
    {
        var group = api.MapGroup("/projects/{projectId:guid}/blueprints").WithTags("Blueprints").RequireAuthorization();
        group.MapGet("/", async (Guid projectId, BlueprintService service, CancellationToken token) =>
            TypedResults.Ok(await service.ListAsync(projectId, token))).WithName("ListBlueprints");
        group.MapPost("/", async (Guid projectId, BlueprintService service, CancellationToken token) =>
        {
            var created = await service.BuildAsync(projectId, token);
            return TypedResults.Created($"/api/v1/projects/{projectId}/blueprints/{created.Version.Id}", created);
        }).WithName("BuildBlueprint");
        group.MapGet("/{versionId:guid}", async (
            Guid projectId,
            Guid versionId,
            BlueprintService service,
            CancellationToken token) =>
            TypedResults.Ok(await service.GetAsync(projectId, versionId, token))).WithName("GetBlueprint");
        group.MapPut("/{versionId:guid}", async (
            Guid projectId,
            Guid versionId,
            SaveBlueprintRequest input,
            BlueprintService service,
            CancellationToken token) =>
            TypedResults.Ok(await service.SaveAsync(projectId, versionId, input, token))).WithName("SaveBlueprint");
        group.MapPost("/{versionId:guid}/approve", async (
            Guid projectId,
            Guid versionId,
            ApproveBlueprintRequest input,
            BlueprintService service,
            CancellationToken token) =>
            TypedResults.Ok(await service.ApproveAsync(projectId, versionId, input, token))).WithName("ApproveBlueprint");
        group.MapPost("/{versionId:guid}/revise", async (
            Guid projectId,
            Guid versionId,
            BlueprintService service,
            CancellationToken token) =>
        {
            var created = await service.ReviseAsync(projectId, versionId, token);
            return TypedResults.Created($"/api/v1/projects/{projectId}/blueprints/{created.Version.Id}", created);
        }).WithName("ReviseBlueprint");
        group.MapGet("/{versionId:guid}/changes", async (
            Guid projectId,
            Guid versionId,
            Guid against,
            BlueprintService service,
            CancellationToken token) =>
            TypedResults.Ok(await service.CompareAsync(projectId, versionId, against, token)))
            .WithName("CompareBlueprints");
    }
}
