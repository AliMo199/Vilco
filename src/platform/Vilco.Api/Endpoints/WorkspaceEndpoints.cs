using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Net.Http.Headers;
using Vilco.Api.Http;
using Vilco.Application.Common;
using Vilco.Application.DesignAssets;
using Vilco.Application.Jobs;
using Vilco.Application.Organizations;
using Vilco.Application.Projects;
using Vilco.Application.Usage;
using Vilco.Domain.DesignAssets;

namespace Vilco.Api.Endpoints;

public static class WorkspaceEndpoints
{
    // Room for multipart boundaries and headers around the file itself.
    private const long MultipartOverheadBytes = 64 * 1024;

    public static void MapOrganizations(this IEndpointRouteBuilder api)
    {
        var group = api.MapGroup("/organizations").WithTags("Organizations").RequireAuthorization();
        group.MapGet("/", async (OrganizationService service, CancellationToken token) =>
            TypedResults.Ok(await service.ListAsync(token))).WithName("ListOrganizations");
        group.MapPost("/", async (CreateOrganizationRequest input, OrganizationService service, CancellationToken token) =>
        {
            var created = await service.CreateAsync(input, token);
            return TypedResults.Created($"/api/v1/organizations/{created.Id}", created);
        }).WithName("CreateOrganization");
        group.MapGet("/{organizationId:guid}/members", async (
            Guid organizationId,
            OrganizationService service,
            CancellationToken token) =>
            TypedResults.Ok(await service.ListMembersAsync(organizationId, token))).WithName("ListMembers");
        group.MapPost("/{organizationId:guid}/members", async (
            Guid organizationId,
            AddMemberRequest input,
            OrganizationService service,
            CancellationToken token) =>
        {
            await service.AddMemberAsync(organizationId, input, token);
            return TypedResults.NoContent();
        }).RequireRateLimiting(TrafficLimits.AuthPolicy).WithName("AddMember");
        group.MapPut("/{organizationId:guid}/members/{userId:guid}", async (
            Guid organizationId,
            Guid userId,
            ChangeRoleRequest input,
            OrganizationService service,
            CancellationToken token) =>
        {
            await service.ChangeRoleAsync(organizationId, userId, input, token);
            return TypedResults.NoContent();
        }).WithName("ChangeMemberRole");
        group.MapDelete("/{organizationId:guid}/members/{userId:guid}", async (
            Guid organizationId,
            Guid userId,
            OrganizationService service,
            CancellationToken token) =>
        {
            await service.RemoveMemberAsync(organizationId, userId, token);
            return TypedResults.NoContent();
        }).WithName("RemoveMember");

        // Deleting needs the name in the body, so it is a POST.
        group.MapPost("/{organizationId:guid}/delete", async (
            Guid organizationId,
            DeleteRequest input,
            DeletionService service,
            CancellationToken token) =>
        {
            await service.DeleteOrganizationAsync(organizationId, input, token);
            return TypedResults.Accepted((string?)null);
        }).WithName("DeleteOrganization");
    }

    public static void MapUsage(this IEndpointRouteBuilder api) =>
        api.MapGet("/organizations/{organizationId:guid}/usage", async (
            Guid organizationId,
            UsageService service,
            CancellationToken token) =>
            TypedResults.Ok(await service.GetAsync(organizationId, token)))
            .WithTags("Organizations")
            .RequireAuthorization()
            .WithName("GetUsage");

    public static void MapProjects(this IEndpointRouteBuilder api)
    {
        var group = api.MapGroup("/projects").WithTags("Projects").RequireAuthorization();
        group.MapGet("/", async (
            ProjectService service,
            CancellationToken token,
            Guid? organizationId = null,
            bool includeArchived = false,
            int page = 1,
            int pageSize = 20) =>
            TypedResults.Ok(await service.ListAsync(organizationId, includeArchived, page, pageSize, token)))
            .WithName("ListProjects");
        group.MapPost("/", async (CreateProjectRequest input, ProjectService service, CancellationToken token) =>
        {
            var created = await service.CreateAsync(input, token);
            return TypedResults.Created($"/api/v1/projects/{created.Id}", created);
        }).WithName("CreateProject");
        group.MapGet("/{projectId:guid}", async (Guid projectId, ProjectService service, CancellationToken token) =>
            TypedResults.Ok(await service.GetAsync(projectId, token))).WithName("GetProject");
        group.MapPut("/{projectId:guid}", async (
            Guid projectId,
            UpdateProjectRequest input,
            ProjectService service,
            CancellationToken token) =>
            TypedResults.Ok(await service.UpdateAsync(projectId, input, token))).WithName("UpdateProject");
        group.MapPost("/{projectId:guid}/archive", async (
            Guid projectId,
            ProjectService service,
            CancellationToken token) =>
            TypedResults.Ok(await service.ArchiveAsync(projectId, token))).WithName("ArchiveProject");
        group.MapPost("/{projectId:guid}/delete", async (
            Guid projectId,
            DeleteRequest input,
            DeletionService service,
            CancellationToken token) =>
        {
            await service.DeleteProjectAsync(projectId, input, token);
            return TypedResults.Accepted((string?)null);
        }).WithName("DeleteProject");
        group.MapGet("/{projectId:guid}/activity", async (
            Guid projectId,
            ProjectService service,
            CancellationToken token,
            int page = 1,
            int pageSize = 20) =>
            TypedResults.Ok(await service.ListActivityAsync(projectId, page, pageSize, token)))
            .WithName("ListProjectActivity");
        group.MapGet("/{projectId:guid}/jobs", async (
            Guid projectId,
            JobService service,
            CancellationToken token,
            int page = 1,
            int pageSize = 20) =>
            TypedResults.Ok(await service.ListAsync(projectId, page, pageSize, token))).WithName("ListProjectJobs");

        var jobs = api.MapGroup("/jobs").WithTags("Jobs").RequireAuthorization();
        jobs.MapGet("/{jobId:guid}", async (Guid jobId, JobService service, CancellationToken token) =>
            TypedResults.Ok(await service.GetAsync(jobId, token))).WithName("GetJob");
        jobs.MapPost("/{jobId:guid}/cancel", async (Guid jobId, JobService service, CancellationToken token) =>
            TypedResults.Ok(await service.CancelAsync(jobId, token))).WithName("CancelJob");
    }

    public static void MapDesignAssets(this IEndpointRouteBuilder api)
    {
        var group = api.MapGroup("/projects/{projectId:guid}/design-assets")
            .WithTags("Design assets")
            .RequireAuthorization();
        group.MapGet("/", async (
            Guid projectId,
            DesignAssetService service,
            CancellationToken token,
            int page = 1,
            int pageSize = 50) =>
            TypedResults.Ok(await service.ListAsync(projectId, page, pageSize, token))).WithName("ListDesignAssets");
        group.MapPost("/", UploadAsync)
            .Accepts<IFormFile>("multipart/form-data")
            .Produces<DesignAssetDto>()
            .Produces<DesignAssetDto>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .WithName("UploadDesignAsset");
        group.MapDelete("/{assetId:guid}", async (
            Guid projectId,
            Guid assetId,
            DesignAssetService service,
            CancellationToken token) =>
        {
            await service.DeleteAsync(projectId, assetId, token);
            return TypedResults.NoContent();
        }).WithName("DeleteDesignAsset");
        group.MapPost("/{assetId:guid}/content-link", async (
            Guid projectId,
            Guid assetId,
            DesignAssetService service,
            CancellationToken token,
            AssetVariantKind variant = AssetVariantKind.Thumbnail) =>
            TypedResults.Ok(await service.CreateLinkAsync(projectId, assetId, variant, token)))
            .WithName("CreateContentLink");

        api.MapGet("/content/{token}", OpenContentAsync)
            .WithTags("Design assets")
            .AllowAnonymous()
            .WithName("OpenContent");
    }

    // Reads the form by hand so that access is checked before any of the body is buffered.
    private static async Task<IResult> UploadAsync(
        Guid projectId,
        HttpRequest request,
        DesignAssetService service,
        UploadLimits limits,
        CancellationToken cancellationToken)
    {
        var project = await service.AuthorizeUploadAsync(projectId, cancellationToken);
        if (!request.HasFormContentType)
        {
            throw new RequestInvalidException("file", "Send one file as multipart/form-data.");
        }

        var maxBody = limits.MaxFileBytes + MultipartOverheadBytes;
        if (request.ContentLength > maxBody)
        {
            throw new UploadRejectedException(
                "file_too_large",
                $"Files can be at most {limits.MaxFileBytes / (1024 * 1024)} MB.",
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

        await using var content = file.OpenReadStream();
        var result = await service.UploadAsync(project, file.FileName, content, cancellationToken);
        return result.Created
            ? TypedResults.Created($"/api/v1/projects/{projectId}/design-assets/{result.Asset.Id}", result.Asset)
            : TypedResults.Ok(result.Asset);
    }

    private static async Task<FileStreamHttpResult> OpenContentAsync(
        string token,
        HttpResponse response,
        ContentService service,
        CancellationToken cancellationToken)
    {
        var linked = await service.OpenAsync(token, cancellationToken);
        var disposition = new ContentDispositionHeaderValue(linked.IsDownload ? "attachment" : "inline");
        disposition.SetHttpFileName(linked.FileName);
        response.Headers.ContentDisposition = disposition.ToString();
        response.Headers.CacheControl = "private, max-age=300";
        return TypedResults.Stream(linked.Content, linked.MediaType);
    }
}
