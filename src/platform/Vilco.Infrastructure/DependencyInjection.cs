using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Vilco.Application.Ai;
using Vilco.Application.Analysis;
using Vilco.Application.Blueprints;
using Vilco.Application.Codebases;
using Vilco.Application.Common;
using Vilco.Application.DesignAssets;
using Vilco.Application.Generation;
using Vilco.Application.Jobs;
using Vilco.Application.Organizations;
using Vilco.Application.Projects;
using Vilco.Application.Requirements;
using Vilco.Application.Usage;
using Vilco.Infrastructure.Analysis;
using Vilco.Infrastructure.Background;
using Vilco.Infrastructure.Generation;
using Vilco.Infrastructure.Identity;
using Vilco.Infrastructure.Messaging;
using Vilco.Infrastructure.Observability;
using Vilco.Infrastructure.Persistence;
using Vilco.Infrastructure.Storage;

namespace Vilco.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddVilcoPlatform(
        this IServiceCollection services,
        IConfiguration configuration,
        IHostEnvironment environment)
    {
        services.AddSingleton(TimeProvider.System);
        services.AddDbContext<VilcoDbContext>(options => options.UseSqlServer(
            Required(configuration, "ConnectionStrings:Vilco"),
            server => server.EnableRetryOnFailure(maxRetryCount: 4)));
        services.AddScoped<IVilcoDbContext>(provider => provider.GetRequiredService<VilcoDbContext>());

        services.AddScoped<AccessControl>();
        services.AddScoped<ActivityRecorder>();
        services.AddScoped<OrganizationService>();
        services.AddScoped<ProjectService>();
        services.AddScoped<DeletionService>();
        services.AddScoped<AiConnectionService>();
        services.AddSingleton<ISecretProtector, SecretProtector>();
        services.AddScoped<UsageService>();
        services.AddScoped<MaintenanceService>();
        services.AddSingleton(configuration.GetSection("Quotas").Get<QuotaLimits>() ?? new QuotaLimits());
        services.AddSingleton(configuration.GetSection("Retention").Get<RetentionOptions>() ?? new RetentionOptions());
        services.AddScoped<DesignAssetService>();
        services.AddScoped<JobService>();
        services.AddScoped<IJobHandler, VerifyAssetHandler>();
        services.AddScoped<IJobHandler, PurgeAssetHandler>();
        services.AddScoped<IJobHandler, PurgeProjectHandler>();
        services.AddScoped<AnalysisService>();
        services.AddScoped<ReviewedDesignReader>();
        services.AddScoped<RequirementService>();
        services.AddScoped<BlueprintService>();
        services.AddScoped<BlueprintReader>();
        services.AddScoped<ContentService>();
        services.AddScoped<GenerationService>();
        services.AddScoped<CodebaseService>();
        services.AddScoped<CodeWorkspace>();
        services.AddScoped<IJobHandler, ImportCodeHandler>();
        services.AddScoped<IJobHandler, WriteCodeHandler>();
        services.AddScoped<IJobHandler, CheckCodeHandler>();
        services.AddSingleton(configuration.GetSection("Code").Get<CodeLimits>() ?? new CodeLimits());
        services.AddScoped<IJobHandler, WriteFilesHandler>();
        services.AddScoped<IJobHandler, BuildProjectHandler>();
        services.AddScoped<IJobHandler, InspectProjectHandler>();
        services.AddScoped<IJobHandler, PackageProjectHandler>();
        services.AddScoped<AnalysisArtifacts>();
        services.AddScoped<IJobHandler, AnalyzeScreenHandler>();
        services.AddScoped<IJobHandler, FinalizeAnalysisHandler>();
        services.AddSingleton(configuration.GetSection("Analysis").Get<AnalysisLimits>() ?? new AnalysisLimits());
        services.AddSingleton(configuration.GetSection("Uploads").Get<UploadLimits>() ?? new UploadLimits());

        AddIdentity(services, configuration, environment);
        AddStorage(services, configuration, environment);
        AddMessaging(services, configuration, environment);
        AddAnalysisServices(services, configuration);
        AddDependencyScan(services, configuration);
        AddWorkers(services, configuration);
        services.AddVilcoTelemetry(configuration);

        services.AddHealthChecks()
            .AddDbContextCheck<VilcoDbContext>("database", tags: ["ready"])
            .AddCheck<StorageHealthCheck>("storage", tags: ["ready"])
            .AddCheck<MessagingHealthCheck>("messaging", tags: ["ready"]);
        return services;
    }

    private static void AddIdentity(
        IServiceCollection services,
        IConfiguration configuration,
        IHostEnvironment environment)
    {
        services.AddIdentityCore<ApplicationUser>(options =>
            {
                // Length over composition rules, following current NIST guidance.
                options.Password.RequiredLength = 12;
                options.Password.RequireDigit = false;
                options.Password.RequireLowercase = false;
                options.Password.RequireUppercase = false;
                options.Password.RequireNonAlphanumeric = false;
                options.Password.RequiredUniqueChars = 5;
                options.User.RequireUniqueEmail = true;
                options.Lockout.MaxFailedAccessAttempts = 5;
                options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
            })
            .AddEntityFrameworkStores<VilcoDbContext>()
            .AddSignInManager()
            .AddDefaultTokenProviders();
        services.Configure<DataProtectionTokenProviderOptions>(options => options.TokenLifespan = TimeSpan.FromHours(2));
        services.Configure<SecurityStampValidatorOptions>(options => options.ValidationInterval = TimeSpan.FromMinutes(1));
        services.AddScoped<IUserDirectory, UserDirectory>();
        services.AddScoped<AccountService>();

        var protection = services.AddDataProtection().SetApplicationName("Vilco");
        if (configuration["DataProtection:KeysDirectory"] is { Length: > 0 } keysDirectory)
        {
            protection.PersistKeysToFileSystem(new DirectoryInfo(keysDirectory));
            if (configuration["DataProtection:CertificatePath"] is { Length: > 0 } certificatePath)
            {
                protection.ProtectKeysWithCertificate(X509CertificateLoader.LoadPkcs12FromFile(
                    certificatePath,
                    configuration["DataProtection:CertificatePassword"]));
            }
        }

        AddEmail(services, configuration, environment);
    }

    private static void AddEmail(
        IServiceCollection services,
        IConfiguration configuration,
        IHostEnvironment environment)
    {
        var publicUrl = Required(configuration, "App:PublicUrl");
        switch (configuration["Email:Provider"])
        {
            case "Smtp":
                Required(configuration, "Email:Smtp:Host");
                Required(configuration, "Email:Smtp:From");
                var options = configuration.GetSection("Email:Smtp").Get<SmtpOptions>()!;
                if (options.AllowUnencrypted && !AllowsLocalProviders(environment))
                {
                    throw new InvalidOperationException("Email needs an encrypted connection outside development.");
                }

                services.AddSingleton(options);
                services.AddSingleton(provider => new SmtpEmailSender(
                    options,
                    publicUrl,
                    provider.GetRequiredService<ILogger<SmtpEmailSender>>()));
                services.AddSingleton<IAccountEmailSender>(provider => provider.GetRequiredService<SmtpEmailSender>());
                services.AddHostedService(provider => provider.GetRequiredService<SmtpEmailSender>());
                break;
            case "Pickup" when AllowsLocalProviders(environment):
                var directory = Path.Combine(
                    environment.ContentRootPath,
                    Required(configuration, "Email:PickupDirectory"));
                services.AddSingleton<IAccountEmailSender>(provider => new PickupDirectoryEmailSender(
                    directory,
                    publicUrl,
                    provider.GetRequiredService<TimeProvider>()));
                break;
            case var other:
                throw new InvalidOperationException(
                    $"Email provider '{other}' is not available in {environment.EnvironmentName}.");
        }
    }

    private static void AddStorage(
        IServiceCollection services,
        IConfiguration configuration,
        IHostEnvironment environment)
    {
        services.AddSingleton<IContentLinkService, ContentLinkService>();
        switch (configuration["Storage:Provider"])
        {
            case "S3":
                foreach (var setting in new[] { "ServiceUrl", "Bucket", "AccessKey", "SecretKey" })
                {
                    Required(configuration, $"Storage:S3:{setting}");
                }

                var options = configuration.GetSection("Storage:S3").Get<S3Options>()!;
                services.AddSingleton<IObjectStorage>(_ => new S3ObjectStorage(options));
                break;
            case "Local" when AllowsLocalProviders(environment):
                var directory = Path.Combine(
                    environment.ContentRootPath,
                    Required(configuration, "Storage:LocalDirectory"));
                services.AddSingleton<IObjectStorage>(_ => new LocalObjectStorage(directory));
                break;
            case var other:
                throw new InvalidOperationException(
                    $"Storage provider '{other}' is not available in {environment.EnvironmentName}.");
        }
    }

    private static void AddMessaging(
        IServiceCollection services,
        IConfiguration configuration,
        IHostEnvironment environment)
    {
        switch (configuration["Messaging:Provider"])
        {
            case "RabbitMq":
                var uri = Required(configuration, "Messaging:RabbitMqUri");
                services.AddSingleton<IEventPublisher>(_ => new RabbitMqEventPublisher(uri));
                break;
            case "Log" when AllowsLocalProviders(environment):
                services.AddSingleton<IEventPublisher, LoggingEventPublisher>();
                break;
            case var other:
                throw new InvalidOperationException(
                    $"Messaging provider '{other}' is not available in {environment.EnvironmentName}.");
        }
    }

    private static void AddAnalysisServices(IServiceCollection services, IConfiguration configuration)
    {
        const long maxResponseBytes = 200 * 1024 * 1024;
        var key = Required(configuration, "Services:Key");
        var designProcessorUrl = new Uri(Required(configuration, "Services:DesignProcessorUrl"));
        var aiOrchestratorUrl = new Uri(Required(configuration, "Services:AiOrchestratorUrl"));
        var generationUrl = new Uri(Required(configuration, "Services:GenerationUrl"));
        var executionUrl = new Uri(Required(configuration, "Services:ExecutionUrl"));
        services.AddSingleton<IModelExecutionLog, ModelExecutionLog>();
        services.AddHttpClient<IDesignProcessor, DesignProcessorClient>(client =>
        {
            client.BaseAddress = designProcessorUrl;
            client.Timeout = TimeSpan.FromSeconds(110);
            client.MaxResponseContentBufferSize = maxResponseBytes;
            client.DefaultRequestHeaders.Add(ServiceClient.KeyHeader, key);
        });

        // An answer and one correction. A model on a normal computer can need minutes for each.
        services.AddHttpClient<IAiOrchestrator, AiOrchestratorClient>(client => Prepare(client, TimeSpan.FromMinutes(14)));
        services.AddHttpClient<ICodeEditor, AiOrchestratorClient>(client => Prepare(client, TimeSpan.FromMinutes(14)));
        services.AddHttpClient<IAiConnectionTester, AiOrchestratorClient>(client => Prepare(client, TimeSpan.FromMinutes(7)));
        void Prepare(HttpClient client, TimeSpan timeout)
        {
            client.BaseAddress = aiOrchestratorUrl;
            client.Timeout = timeout;
            client.DefaultRequestHeaders.Add(ServiceClient.KeyHeader, key);
        }

        services.AddHttpClient<IGenerationEngine, GenerationEngineClient>(client =>
        {
            client.BaseAddress = generationUrl;
            client.Timeout = TimeSpan.FromSeconds(60);
            client.DefaultRequestHeaders.Add(ServiceClient.KeyHeader, key);
        });

        // Longer than the sandbox's own limit, plus waiting for a free slot.
        services.AddHttpClient<IExecutionService, ExecutionServiceClient>(PrepareExecution);
        services.AddHttpClient<ICodeChecker, ExecutionServiceClient>(PrepareExecution);
        void PrepareExecution(HttpClient client)
        {
            client.BaseAddress = executionUrl;
            client.Timeout = TimeSpan.FromMinutes(14);
            client.MaxResponseContentBufferSize = maxResponseBytes;
            client.DefaultRequestHeaders.Add(ServiceClient.KeyHeader, key);
        }
    }

    private static void AddDependencyScan(IServiceCollection services, IConfiguration configuration)
    {
        var options = configuration.GetSection("DependencyScan").Get<DependencyScanOptions>() ?? new DependencyScanOptions();
        services.AddMemoryCache();
        services.AddSingleton(options);
        services.AddHttpClient<IDependencyScanner, OsvScanner>(client =>
        {
            client.BaseAddress = options.Url;
            client.Timeout = TimeSpan.FromSeconds(30);
            client.MaxResponseContentBufferSize = 10 * 1024 * 1024;
        });
    }

    private static void AddWorkers(IServiceCollection services, IConfiguration configuration)
    {
        var options = configuration.GetSection("Workers").Get<WorkerOptions>() ?? new WorkerOptions();
        services.AddSingleton(options);
        services.AddSingleton<JobRunner>();
        services.AddSingleton<OutboxDispatcher>();
        if (options.Enabled)
        {
            services.AddHostedService<PlatformWorker>();
        }
    }

    // Local providers skip durability and delivery guarantees, so other environments refuse to start with them.
    private static bool AllowsLocalProviders(IHostEnvironment environment) =>
        environment.IsDevelopment() || environment.IsEnvironment("Testing");

    private static string Required(IConfiguration configuration, string key) =>
        configuration[key] is { Length: > 0 } value
            ? value
            : throw new InvalidOperationException($"Configuration value '{key}' is required.");

    private sealed class StorageHealthCheck(IObjectStorage storage) : IHealthCheck
    {
        public async Task<HealthCheckResult> CheckHealthAsync(
            HealthCheckContext context,
            CancellationToken cancellationToken = default)
        {
            await storage.CheckAsync(cancellationToken);
            return HealthCheckResult.Healthy();
        }
    }

    private sealed class MessagingHealthCheck(IEventPublisher publisher) : IHealthCheck
    {
        public async Task<HealthCheckResult> CheckHealthAsync(
            HealthCheckContext context,
            CancellationToken cancellationToken = default)
        {
            await publisher.CheckAsync(cancellationToken);
            return HealthCheckResult.Healthy();
        }
    }
}
