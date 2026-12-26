using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Vilco.Application.Analysis;
using Vilco.Domain.Analysis;
using Vilco.Infrastructure.Persistence;

namespace Vilco.Infrastructure.Analysis;

public static class ServiceClient
{
    public const string KeyHeader = "X-Vilco-Service-Key";

    public static async Task<T> ReadAsync<T>(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<T>(AnalysisJson.Options, cancellationToken)
            ?? throw new InvalidDataException("The service returned an empty answer.");
    }
}

public sealed class DesignProcessorClient(HttpClient client) : IDesignProcessor
{
    public Task<NormalizedImage> NormalizeAsync(Stream image, CancellationToken cancellationToken) =>
        SendImageAsync<NormalizedImage>("v1/normalize", image, cancellationToken);

    public Task<Observation> ObserveAsync(Stream image, CancellationToken cancellationToken) =>
        SendImageAsync<Observation>("v1/observe", image, cancellationToken);

    public async Task<CrossScreenAnalysis> CompareAsync(
        IReadOnlyList<CrossScreenInput> screens,
        CancellationToken cancellationToken)
    {
        using var response = await client.PostAsJsonAsync(
            "v1/cross-screen",
            new { screens },
            AnalysisJson.Options,
            cancellationToken);
        return await ServiceClient.ReadAsync<CrossScreenAnalysis>(response, cancellationToken);
    }

    public async Task<PageComparison> ComparePageAsync(
        byte[] designPng,
        byte[] pagePng,
        int pageWidth,
        IReadOnlyList<ExpectedElement> elements,
        CancellationToken cancellationToken)
    {
        using var response = await client.PostAsJsonAsync(
            "v1/compare",
            new { designPng, pagePng, pageWidth, elements },
            AnalysisJson.Options,
            cancellationToken);
        return response.StatusCode is HttpStatusCode.UnprocessableEntity or HttpStatusCode.RequestEntityTooLarge
            ? throw new UndecodableImageException()
            : await ServiceClient.ReadAsync<PageComparison>(response, cancellationToken);
    }

    private async Task<T> SendImageAsync<T>(string path, Stream image, CancellationToken cancellationToken)
    {
        using var response = await client.PostAsync(path, new StreamContent(image), cancellationToken);
        return response.StatusCode == HttpStatusCode.UnprocessableEntity
            ? throw new UndecodableImageException()
            : await ServiceClient.ReadAsync<T>(response, cancellationToken);
    }
}

public sealed class AiOrchestratorClient(HttpClient client) : IAiOrchestrator
{
    public async Task<ExternalProvider?> GetProviderAsync(CancellationToken cancellationToken)
    {
        using var response = await client.GetAsync("v1/provider", cancellationToken);
        return (await ServiceClient.ReadAsync<ProviderStatus>(response, cancellationToken)).External;
    }

    public async Task<AiScreenResult> AnalyzeScreenAsync(
        byte[] imagePng,
        ScreenObservations observations,
        CancellationToken cancellationToken)
    {
        using var response = await client.PostAsJsonAsync(
            "v1/screen-analysis",
            new { imagePng, observations },
            AnalysisJson.Options,
            cancellationToken);
        return await ServiceClient.ReadAsync<AiScreenResult>(response, cancellationToken);
    }

    private sealed record ProviderStatus(ExternalProvider? External);
}

public sealed class ModelExecutionLog(IServiceScopeFactory scopes) : IModelExecutionLog
{
    public async Task RecordAsync(IReadOnlyList<ModelExecution> executions, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<VilcoDbContext>();
        database.ModelExecutions.AddRange(executions);
        await database.SaveChangesAsync(cancellationToken);
    }
}
