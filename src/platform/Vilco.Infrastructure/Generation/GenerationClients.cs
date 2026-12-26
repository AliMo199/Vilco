using System.Net;
using System.Net.Http.Json;
using Vilco.Application.Analysis;
using Vilco.Application.Blueprints;
using Vilco.Application.Codebases;
using Vilco.Application.Generation;
using Vilco.Application.Jobs;
using Vilco.Infrastructure.Analysis;

namespace Vilco.Infrastructure.Generation;

public sealed class GenerationEngineClient(HttpClient client) : IGenerationEngine
{
    public async Task<GeneratedProject> GenerateAsync(
        BlueprintDocument document,
        IReadOnlyDictionary<string, int> shifts,
        CancellationToken cancellationToken)
    {
        using var response = await client.PostAsJsonAsync(
            "v1/generate",
            new { Blueprint = document, shifts },
            BlueprintJson.Options,
            cancellationToken);
        return response.StatusCode == HttpStatusCode.UnprocessableEntity
            ? throw new PermanentJobException("blueprint_unsupported", "This Blueprint cannot be generated.")
            : await ServiceClient.ReadAsync<GeneratedProject>(response, cancellationToken);
    }
}

public sealed class ExecutionServiceClient(HttpClient client) : IExecutionService, ICodeChecker
{
    public Task<BuildResult> BuildAsync(GeneratedProject project, CancellationToken cancellationToken) =>
        PostAsync<BuildResult>(
            "v1/runs",
            new { project.AdapterId, project.Files, project.Pages, project.Flows, project.Accounts },
            cancellationToken);

    public Task<CodeCheckResult> CheckAsync(
        IReadOnlyList<CheckFile> files,
        IReadOnlyList<string> directories,
        CancellationToken cancellationToken) =>
        PostAsync<CodeCheckResult>("v1/code-checks", new { files, directories }, cancellationToken);

    private async Task<T> PostAsync<T>(string path, object body, CancellationToken cancellationToken)
    {
        HttpResponseMessage response;
        try
        {
            response = await client.PostAsJsonAsync(path, body, AnalysisJson.Options, cancellationToken);
        }
        catch (HttpRequestException)
        {
            throw Unavailable();
        }

        using (response)
        {
            return response.StatusCode == HttpStatusCode.ServiceUnavailable
                ? throw Unavailable()
                : await ServiceClient.ReadAsync<T>(response, cancellationToken);
        }
    }

    private static TransientJobException Unavailable() =>
        new("sandbox_unavailable", "The build environment is not available. Try again later.");
}
