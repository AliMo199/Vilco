using System.Diagnostics;
using System.Diagnostics.Metrics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using Vilco.Application.Jobs;
using Vilco.Domain.Generation;
using Vilco.Domain.Jobs;
using Vilco.Infrastructure.Persistence;

namespace Vilco.Infrastructure.Observability;

/// <summary>Numbers and traces about how Vilco runs. They never contain names, texts, pictures or links.</summary>
public static class Telemetry
{
    public const string Name = "Vilco";

    // Signed links are credentials, so requests with one are not traced.
    private const string ContentPath = "/api/v1/content";

    private static readonly Meter Meter = new(Name);

    private static readonly Counter<long> Jobs = Meter.CreateCounter<long>("vilco.jobs.finished");

    private static readonly Histogram<double> JobDuration = Meter.CreateHistogram<double>("vilco.jobs.duration", "s");

    private static readonly Counter<long> Generations = Meter.CreateCounter<long>("vilco.generations.finished");

    private static readonly Counter<double> AiCost = Meter.CreateCounter<double>("vilco.ai.cost", "USD");

    private static readonly Counter<long> AiCalls = Meter.CreateCounter<long>("vilco.ai.calls");

    private static readonly Counter<long> Quotas = Meter.CreateCounter<long>("vilco.quota.rejections");

    private static BacklogSnapshot _backlog = new(0, 0, 0, 0);

    static Telemetry()
    {
        Meter.CreateObservableGauge("vilco.jobs.waiting", () => _backlog.WaitingJobs);
        Meter.CreateObservableGauge("vilco.jobs.oldest_waiting", () => _backlog.OldestWaitingSeconds, "s");
        Meter.CreateObservableGauge("vilco.outbox.waiting", () => _backlog.WaitingEvents);
        Meter.CreateObservableGauge("vilco.purges.overdue", () => _backlog.OverduePurges);
    }

    public static ActivitySource Source { get; } = new(Name);

    public static void JobFinished(string type, JobStatus status, TimeSpan duration)
    {
        Jobs.Add(1, new("type", type), new("status", status.ToString()));
        JobDuration.Record(duration.TotalSeconds, new KeyValuePair<string, object?>("type", type));
    }

    public static void GenerationFinished(GenerationStatus status) =>
        Generations.Add(1, new KeyValuePair<string, object?>("status", status.ToString()));

    public static void AiCalled(string provider, string model, string outcome, decimal costUsd)
    {
        var tags = new TagList { { "provider", provider }, { "model", model }, { "outcome", outcome } };
        AiCalls.Add(1, tags);
        AiCost.Add((double)costUsd, tags);
    }

    public static void QuotaRejected(string quota) =>
        Quotas.Add(1, new KeyValuePair<string, object?>("quota", quota));

    /// <summary>Reads how much work is waiting. Called every half minute by the worker.</summary>
    public static async Task<BacklogSnapshot> MeasureBacklogAsync(
        VilcoDbContext database,
        DateTime nowUtc,
        CancellationToken cancellationToken)
    {
        var waiting = database.Jobs.Where(job => job.Status == JobStatus.Queued && job.AvailableAtUtc <= nowUtc);
        var oldest = await waiting.MinAsync(job => (DateTime?)job.AvailableAtUtc, cancellationToken);
        var overdue = nowUtc.AddHours(-24);
        return _backlog = new BacklogSnapshot(
            await waiting.CountAsync(cancellationToken),
            oldest is { } since ? (nowUtc - since).TotalSeconds : 0,
            await database.OutboxMessages.CountAsync(
                message => message.DispatchedAtUtc == null && message.OccurredAtUtc < nowUtc.AddMinutes(-1),
                cancellationToken),
            await database.Projects.IgnoreQueryFilters().CountAsync(
                project => project.DeletedAtUtc < overdue && project.PurgedAtUtc == null,
                cancellationToken));
    }

    /// <summary>Sends to any OpenTelemetry collector. Nothing is sent without the standard endpoint setting.</summary>
    public static void AddVilcoTelemetry(this IServiceCollection services, IConfiguration configuration)
    {
        if (string.IsNullOrEmpty(configuration["OTEL_EXPORTER_OTLP_ENDPOINT"]))
        {
            return;
        }

        services.AddOpenTelemetry()
            .ConfigureResource(resource => resource.AddService("vilco-api"))
            .WithMetrics(metrics => metrics
                .AddMeter(Name)
                .AddAspNetCoreInstrumentation()
                .AddHttpClientInstrumentation()
                .AddMeter("System.Runtime")
                .AddOtlpExporter())
            .WithTracing(traces => traces
                .AddSource(Name)
                .AddAspNetCoreInstrumentation(options =>
                    options.Filter = context => !context.Request.Path.StartsWithSegments(ContentPath))
                .AddHttpClientInstrumentation()
                .AddOtlpExporter());
    }
}

public sealed record BacklogSnapshot(int WaitingJobs, double OldestWaitingSeconds, int WaitingEvents, int OverduePurges);
