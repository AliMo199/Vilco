using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Vilco.Application.Ai;
using Vilco.Application.Analysis;
using Vilco.Application.Codebases;
using Vilco.Domain.Analysis;
using Vilco.Domain.Operations;
using Vilco.Infrastructure.Observability;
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

public sealed class AiOrchestratorClient(HttpClient client) : IAiOrchestrator, IAiConnectionTester, ICodeEditor
{
    public Task<AiModels> ListModelsAsync(AiConnectionData connection, CancellationToken cancellationToken) =>
        PostAsync<AiModels>("v1/models", connection, cancellationToken);

    public Task<AiTestResult> TestAsync(AiConnectionData connection, CancellationToken cancellationToken) =>
        PostAsync<AiTestResult>("v1/connection-test", connection, cancellationToken);

    public Task<AiScreenResult> AnalyzeScreenAsync(
        AiConnectionData connection,
        byte[] imagePng,
        ScreenObservations observations,
        CancellationToken cancellationToken) =>
        PostAsync<AiScreenResult>("v1/screen-analysis", new { connection, imagePng, observations }, cancellationToken);

    public Task<CodeChangeAnswer> ChangeAsync(CodeChangeOrder order, CancellationToken cancellationToken) =>
        PostAsync<CodeChangeAnswer>("v1/code-change", order, cancellationToken);

    private async Task<T> PostAsync<T>(string path, object body, CancellationToken cancellationToken)
    {
        using var response = await client.PostAsJsonAsync(path, body, AnalysisJson.Options, cancellationToken);
        return await ServiceClient.ReadAsync<T>(response, cancellationToken);
    }
}

public sealed class ModelExecutionLog(IServiceScopeFactory scopes) : IModelExecutionLog
{
    public async Task RecordAsync(IReadOnlyList<ModelExecution> executions, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<VilcoDbContext>();
        database.ModelExecutions.AddRange(executions);
        var projectIds = executions.Select(execution => execution.ProjectId).Distinct().ToList();
        var organizations = await database.Projects.IgnoreQueryFilters()
            .Where(project => projectIds.Contains(project.Id))
            .ToDictionaryAsync(project => project.Id, project => project.OrganizationId, cancellationToken);
        database.UsageRecords.AddRange(executions.Select(execution => new UsageRecord
        {
            OrganizationId = organizations[execution.ProjectId],
            ProjectId = execution.ProjectId,
            SubjectId = execution.RunId,
            Operation = UsageOperations.Ai,
            Quantity = execution.InputTokens + execution.OutputTokens,
            EstimatedCostUsd = execution.EstimatedCostUsd,
            OccurredAtUtc = execution.OccurredAtUtc,
        }));
        await database.SaveChangesAsync(cancellationToken);
        foreach (var execution in executions)
        {
            Telemetry.AiCalled(execution.Provider, execution.Model, execution.Outcome, execution.EstimatedCostUsd);
        }
    }
}
