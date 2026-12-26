using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Vilco.Application.Common;
using Vilco.Application.Jobs;
using Vilco.Domain.DesignAssets;
using Vilco.Domain.Jobs;
using Vilco.Domain.Operations;
using Vilco.Infrastructure.Background;

namespace Vilco.IntegrationTests;

[Collection(PlatformCollection.Name)]
public sealed class BackgroundWorkTests(PlatformFixture platform)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Concurrent_workers_run_each_job_once()
    {
        await platform.DrainJobsAsync();
        var (user, projectId) = await CreateProjectAsync();
        for (var index = 0; index < 12; index++)
        {
            await user.UploadAsync(projectId, Samples.Png());
        }

        var runners = Enumerable.Range(0, 4).Select(_ => CreateRunner());
        var counts = await Task.WhenAll(runners.Select(async runner =>
        {
            var count = 0;
            while (await runner.RunNextAsync(Token))
            {
                count++;
            }

            return count;
        }));

        var jobs = await LoadJobsAsync(projectId);
        Assert.Equal(12, counts.Sum());
        Assert.All(jobs, job => Assert.Equal((JobStatus.Succeeded, 1), (job.Status, job.AttemptCount)));
    }

    [Fact]
    public async Task Expired_lease_is_recovered_by_another_worker()
    {
        var (user, projectId) = await CreateProjectAsync();
        await user.UploadAsync(projectId, Samples.Png());
        await SimulateCrashAsync(projectId, attempts: 1);

        await platform.DrainJobsAsync();

        var job = Assert.Single(await LoadJobsAsync(projectId));
        Assert.Equal((JobStatus.Succeeded, 2), (job.Status, job.AttemptCount));
    }

    [Fact]
    public async Task Job_that_keeps_crashing_fails_instead_of_looping()
    {
        var (user, projectId) = await CreateProjectAsync();
        await user.UploadAsync(projectId, Samples.Png());
        await SimulateCrashAsync(projectId, attempts: 3);

        await platform.DrainJobsAsync();

        var job = Assert.Single(await LoadJobsAsync(projectId));
        Assert.Equal((JobStatus.Failed, "attempts_exhausted"), (job.Status, job.FailureCode));
        Assert.Equal(AssetProcessingStatus.Failed, await LoadAssetStatusAsync(projectId));
    }

    [Fact]
    public async Task Tampered_content_fails_verification_and_can_be_uploaded_again()
    {
        var (user, projectId) = await CreateProjectAsync();
        var image = Samples.Png();
        await user.UploadAsync(projectId, image);
        var directory = Directory.GetDirectories(
            platform.ObjectDirectory,
            projectId.ToString("N"),
            SearchOption.AllDirectories).Single();
        var file = Directory.GetFiles(directory, "*", SearchOption.AllDirectories).Single();
        await File.WriteAllTextAsync(file, "tampered", Token);

        await platform.DrainJobsAsync();
        Assert.Equal("hash_mismatch", Assert.Single(await LoadJobsAsync(projectId)).FailureCode);
        Assert.Equal(AssetProcessingStatus.Failed, await LoadAssetStatusAsync(projectId));

        Assert.Equal(201, (await user.UploadAsync(projectId, image)).Status);
        await platform.DrainJobsAsync();
        Assert.Equal(AssetProcessingStatus.Ready, await LoadAssetStatusAsync(projectId));
    }

    [Fact]
    public async Task Queued_job_can_be_cancelled()
    {
        var (user, projectId) = await CreateProjectAsync();
        await user.UploadAsync(projectId, Samples.Png());
        var jobId = Assert.Single(await LoadJobsAsync(projectId)).Id;

        var cancelled = await user.SendAsync(HttpMethod.Post, $"/api/v1/jobs/{jobId}/cancel");
        await platform.DrainJobsAsync();

        Assert.Equal("Cancelled", cancelled.Json!["status"]!.ToString());
        Assert.Equal(AssetProcessingStatus.Cancelled, await LoadAssetStatusAsync(projectId));
        Assert.Equal("job_finished", (await user.SendAsync(HttpMethod.Post, $"/api/v1/jobs/{jobId}/cancel")).Code);
    }

    [Fact]
    public async Task Events_are_published_once_and_retried_after_a_broker_failure()
    {
        // Events of other tests go first. Otherwise a long backlog outlasts the first retry delay of two seconds.
        await DispatchAllAsync(new RecordingPublisher(fail: false));
        var (user, projectId) = await CreateProjectAsync();
        await user.UploadAsync(projectId, Samples.Png());
        await DispatchAllAsync(new RecordingPublisher(fail: true));

        await platform.WithDatabaseAsync(database => database.OutboxMessages
            .Where(message => message.ProjectId == projectId)
            .ExecuteUpdateAsync(update => update.SetProperty(message => message.NextAttemptAtUtc, DateTime.UnixEpoch), Token));

        var working = new RecordingPublisher(fail: false);
        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => DispatchAllAsync(working)));

        var published = Assert.Single(working.Messages, message => message.ProjectId == projectId);
        Assert.Equal("DesignUploadAccepted", published.Type);
        Assert.Equal(2, published.AttemptCount);
    }

    private async Task<(TestUser User, Guid ProjectId)> CreateProjectAsync()
    {
        var user = await platform.RegisterAsync();
        return (user, await user.CreateProjectAsync());
    }

    private async Task DispatchAllAsync(IEventPublisher publisher)
    {
        while (await CreateDispatcher(publisher).DispatchBatchAsync(Token) > 0)
        {
        }
    }

    private JobRunner CreateRunner() => new(
        platform.Services.GetRequiredService<IServiceScopeFactory>(),
        TimeProvider.System,
        NullLogger<JobRunner>.Instance);

    private OutboxDispatcher CreateDispatcher(IEventPublisher publisher) => new(
        platform.Services.GetRequiredService<IServiceScopeFactory>(),
        publisher,
        TimeProvider.System,
        NullLogger<OutboxDispatcher>.Instance);

    private Task<List<PlatformJob>> LoadJobsAsync(Guid projectId) => platform.WithDatabaseAsync(database =>
        database.Jobs.AsNoTracking()
            .Where(job => job.ProjectId == projectId && job.Type == JobTypes.VerifyAsset)
            .ToListAsync(Token));

    private Task<AssetProcessingStatus> LoadAssetStatusAsync(Guid projectId) => platform.WithDatabaseAsync(database =>
        database.DesignAssets
            .Where(asset => asset.ProjectId == projectId)
            .Select(asset => asset.ProcessingStatus)
            .SingleAsync(Token));

    /// <summary>Leaves the job as a dead worker would: running, with a lease in the past.</summary>
    private Task<int> SimulateCrashAsync(Guid projectId, int attempts) => platform.WithDatabaseAsync(database =>
        database.Jobs.Where(job => job.ProjectId == projectId).ExecuteUpdateAsync(
            update => update
                .SetProperty(job => job.Status, JobStatus.Running)
                .SetProperty(job => job.AttemptCount, attempts)
                .SetProperty(job => job.LeaseOwner, "dead-worker")
                .SetProperty(job => job.LeaseExpiresAtUtc, DateTime.UtcNow.AddMinutes(-1)),
            Token));

    private sealed class RecordingPublisher(bool fail) : IEventPublisher
    {
        public ConcurrentBag<OutboxMessage> Messages { get; } = [];

        public Task PublishAsync(OutboxMessage message, CancellationToken cancellationToken)
        {
            if (fail)
            {
                throw new InvalidOperationException("broker unavailable");
            }

            Messages.Add(message);
            return Task.CompletedTask;
        }

        public Task CheckAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
