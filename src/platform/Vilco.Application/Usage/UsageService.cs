using Microsoft.EntityFrameworkCore;
using Vilco.Application.Common;
using Vilco.Domain.Codebases;
using Vilco.Domain.Generation;
using Vilco.Domain.Operations;
using Vilco.Domain.Organizations;

namespace Vilco.Application.Usage;

/// <summary>Limits for each organization. Months are calendar months in UTC.</summary>
public sealed record QuotaLimits
{
    public int MaxProjects { get; init; } = 100;

    public long MaxStorageBytes { get; init; } = 5L * 1024 * 1024 * 1024;

    public int MaxScreensPerMonth { get; init; } = 2000;

    public int MaxGenerationsPerMonth { get; init; } = 200;

    public int MaxCodeChangesPerMonth { get; init; } = 500;

    public int MaxRunningGenerations { get; init; } = 3;

    public decimal MaxAiCostPerMonthUsd { get; init; } = 50;
}

public sealed record QuotaDto(string Key, decimal Used, decimal? Limit);

public sealed record UsageDto(DateTime MonthStartUtc, DateTime MonthEndUtc, IReadOnlyList<QuotaDto> Items);

/// <summary>Thrown when a request would go past a limit of the organization.</summary>
public sealed class QuotaExceededException(string quota, string message)
    : ApplicationFailureException("quota_exceeded", message)
{
    public string Quota { get; } = quota;
}

/// <summary>Records what organizations use and stops work that would go past their limits. The caller saves.</summary>
public sealed class UsageService(
    IVilcoDbContext database,
    AccessControl access,
    QuotaLimits limits,
    TimeProvider clock)
{
    private DateTime NowUtc => clock.GetUtcNow().UtcDateTime;

    private DateTime MonthStartUtc => new(NowUtc.Year, NowUtc.Month, 1, 0, 0, 0, DateTimeKind.Utc);

    public async Task<UsageDto> GetAsync(Guid organizationId, CancellationToken cancellationToken)
    {
        await access.RequireOrganizationAsync(organizationId, OrganizationRole.Member, cancellationToken);
        var month = await ReadMonthAsync(organizationId, cancellationToken);
        return new UsageDto(
            MonthStartUtc,
            MonthStartUtc.AddMonths(1),
            [
                new("projects", await CountProjectsAsync(organizationId, cancellationToken), limits.MaxProjects),
                new("storage_bytes", await ReadStorageAsync(organizationId, cancellationToken), limits.MaxStorageBytes),
                new("analyzed_screens", month.Quantity(UsageOperations.Analysis), limits.MaxScreensPerMonth),
                new("generations", month.Quantity(UsageOperations.Generation), limits.MaxGenerationsPerMonth),
                new("code_changes", month.Quantity(UsageOperations.CodeChange), limits.MaxCodeChangesPerMonth),
                new("build_minutes", Math.Round(month.Quantity(UsageOperations.Build) / 60m, 2), null),
                new("ai_cost_usd", Math.Round(month.CostUsd, 2), limits.MaxAiCostPerMonthUsd),
            ]);
    }

    public async Task ReserveProjectAsync(Guid organizationId, CancellationToken cancellationToken)
    {
        await LockAsync(organizationId, cancellationToken);
        if (await CountProjectsAsync(organizationId, cancellationToken) >= limits.MaxProjects)
        {
            throw new QuotaExceededException(
                "projects",
                $"Your organization has reached its limit of {limits.MaxProjects} projects. Delete one that you no longer need.");
        }
    }

    /// <summary>
    /// Counts stored uploads and downloads. Uploads that arrive together do not wait for each other, so together they can
    /// go past the limit by their own size.
    /// </summary>
    public async Task EnsureStorageAsync(Guid organizationId, long newBytes, CancellationToken cancellationToken)
    {
        if (await ReadStorageAsync(organizationId, cancellationToken) + newBytes > limits.MaxStorageBytes)
        {
            throw new QuotaExceededException(
                "storage_bytes",
                $"Your organization has used its {limits.MaxStorageBytes / (1024 * 1024)} MB of storage. Delete designs or "
                + "projects that you no longer need.");
        }
    }

    public async Task ReserveAnalysisAsync(
        Guid organizationId,
        Guid projectId,
        Guid runId,
        Guid userId,
        int screens,
        bool isExternal,
        CancellationToken cancellationToken)
    {
        await LockAsync(organizationId, cancellationToken);
        var month = await ReadMonthAsync(organizationId, cancellationToken);
        if (month.Quantity(UsageOperations.Analysis) + screens > limits.MaxScreensPerMonth)
        {
            throw MonthlyLimit("analyzed_screens", $"{limits.MaxScreensPerMonth} analyzed screens");
        }

        if (isExternal)
        {
            EnsureAiBudget(month);
        }

        Record(organizationId, projectId, runId, userId, UsageOperations.Analysis, screens);
    }

    public async Task ReserveGenerationAsync(
        Guid organizationId,
        ProjectGeneration generation,
        CancellationToken cancellationToken)
    {
        await LockAsync(organizationId, cancellationToken);
        var month = await ReadMonthAsync(organizationId, cancellationToken);
        if (month.Quantity(UsageOperations.Generation) >= limits.MaxGenerationsPerMonth)
        {
            throw MonthlyLimit("generations", $"{limits.MaxGenerationsPerMonth} generations");
        }

        var running = await database.Generations.CountAsync(
            other => other.Status == GenerationStatus.Running
                && database.Projects.Any(project => project.Id == other.ProjectId && project.OrganizationId == organizationId),
            cancellationToken);
        if (running >= limits.MaxRunningGenerations)
        {
            throw new QuotaExceededException(
                "running_generations",
                $"Your organization can generate {limits.MaxRunningGenerations} applications at the same time. Wait until one is done.");
        }

        Record(
            organizationId,
            generation.ProjectId,
            generation.Id,
            generation.RequestedByUserId,
            UsageOperations.Generation,
            1);
    }

    public async Task ReserveCodeChangeAsync(
        Guid organizationId,
        CodeChange change,
        CancellationToken cancellationToken)
    {
        await LockAsync(organizationId, cancellationToken);
        var month = await ReadMonthAsync(organizationId, cancellationToken);
        if (month.Quantity(UsageOperations.CodeChange) >= limits.MaxCodeChangesPerMonth)
        {
            throw MonthlyLimit("code_changes", $"{limits.MaxCodeChangesPerMonth} code changes");
        }

        EnsureAiBudget(month);
        Record(organizationId, change.ProjectId, change.Id, change.RequestedByUserId, UsageOperations.CodeChange, 1);
    }

    public async Task EnsureAiBudgetAsync(Guid organizationId, CancellationToken cancellationToken) =>
        EnsureAiBudget(await ReadMonthAsync(organizationId, cancellationToken));

    public void Record(
        Guid organizationId,
        Guid projectId,
        Guid subjectId,
        Guid? userId,
        string operation,
        long quantity) =>
        database.UsageRecords.Add(new UsageRecord
        {
            OrganizationId = organizationId,
            ProjectId = projectId,
            SubjectId = subjectId,
            UserId = userId,
            Operation = operation,
            Quantity = quantity,
            OccurredAtUtc = NowUtc,
        });

    private void EnsureAiBudget(MonthlyUsage month)
    {
        if (month.CostUsd >= limits.MaxAiCostPerMonthUsd)
        {
            throw MonthlyLimit("ai_cost_usd", $"${limits.MaxAiCostPerMonthUsd:0.##} for external AI");
        }
    }

    private static QuotaExceededException MonthlyLimit(string quota, string amount) =>
        new(quota, $"Your organization has used its {amount} for this month. The limit starts again on the first of next month.");

    /// <summary>Must happen before counting. See <see cref="Organization.ReserveUsage"/>.</summary>
    private async Task LockAsync(Guid organizationId, CancellationToken cancellationToken) =>
        (await database.Organizations.FirstAsync(organization => organization.Id == organizationId, cancellationToken))
        .ReserveUsage(NowUtc);

    private Task<int> CountProjectsAsync(Guid organizationId, CancellationToken cancellationToken) =>
        database.Projects.CountAsync(project => project.OrganizationId == organizationId, cancellationToken);

    private async Task<long> ReadStorageAsync(Guid organizationId, CancellationToken cancellationToken)
    {
        var projects = database.Projects
            .Where(project => project.OrganizationId == organizationId)
            .Select(project => project.Id);
        var designs = await database.DesignAssets
            .Where(asset => projects.Contains(asset.ProjectId) && asset.DeletedAtUtc == null)
            .SumAsync(asset => asset.FileSizeBytes, cancellationToken);
        var archives = await database.Generations
            .Where(generation => projects.Contains(generation.ProjectId))
            .SumAsync(generation => generation.ArchiveSizeBytes, cancellationToken);
        var code = await database.CodeVersions
            .Where(version => projects.Contains(version.ProjectId))
            .SumAsync(version => version.ArchiveSizeBytes, cancellationToken);
        return designs + archives + code;
    }

    private async Task<MonthlyUsage> ReadMonthAsync(Guid organizationId, CancellationToken cancellationToken)
    {
        var start = MonthStartUtc;
        var rows = await database.UsageRecords
            .Where(record => record.OrganizationId == organizationId && record.OccurredAtUtc >= start)
            .GroupBy(record => record.Operation)
            .Select(group => new
            {
                Operation = group.Key,
                Quantity = group.Sum(record => record.Quantity),
                Cost = group.Sum(record => record.EstimatedCostUsd),
            })
            .ToListAsync(cancellationToken);
        return new MonthlyUsage(
            rows.ToDictionary(row => row.Operation, row => row.Quantity, StringComparer.Ordinal),
            rows.Sum(row => row.Cost));
    }

    private sealed record MonthlyUsage(IReadOnlyDictionary<string, long> Quantities, decimal CostUsd)
    {
        public long Quantity(string operation) => Quantities.GetValueOrDefault(operation);
    }
}
