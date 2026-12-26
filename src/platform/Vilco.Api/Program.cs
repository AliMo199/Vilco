using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Vilco.Api.Endpoints;
using Vilco.Api.Http;
using Vilco.Application.Common;
using Vilco.Infrastructure;
using Vilco.Infrastructure.Persistence;

var builder = WebApplication.CreateBuilder(args);
var isLocal = builder.Environment.IsDevelopment() || builder.Environment.IsEnvironment("Testing");

builder.WebHost.ConfigureKestrel(options =>
{
    options.AddServerHeader = false;
    options.Limits.MaxRequestBodySize = 1024 * 1024;
});
if (!isLocal)
{
    builder.Logging.ClearProviders().AddJsonConsole(options => options.IncludeScopes = true);
}

builder.Services.AddVilcoPlatform(builder.Configuration, builder.Environment);
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<IRequestContext, HttpRequestContext>();
builder.Services.ConfigureHttpJsonOptions(options =>
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter(namingPolicy: null, allowIntegerValues: false)));
builder.Services.AddProblemDetails(options => options.CustomizeProblemDetails = problem =>
    problem.ProblemDetails.Extensions["correlationId"] = problem.HttpContext.GetCorrelationId());
builder.Services.AddExceptionHandler<FailureHandler>();

// Unreadable bodies go through FailureHandler in every environment, not only Development.
builder.Services.Configure<RouteHandlerOptions>(options => options.ThrowOnBadRequest = true);
builder.Services.AddOpenApi();

builder.Services.AddAuthentication(IdentityConstants.ApplicationScheme).AddIdentityCookies(cookies =>
    cookies.ApplicationCookie!.Configure(options =>
    {
        options.Cookie.Name = isLocal ? "vilco.session" : "__Host-vilco.session";
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = SameSiteMode.Strict;
        options.Cookie.SecurePolicy = isLocal ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always;
        options.ExpireTimeSpan = TimeSpan.FromHours(8);
        options.SlidingExpiration = true;
        options.Events.OnRedirectToLogin = context =>
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return Task.CompletedTask;
        };
        options.Events.OnRedirectToAccessDenied = context =>
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return Task.CompletedTask;
        };
    }));

// Endpoints are private unless they opt out.
builder.Services.AddAuthorizationBuilder().SetFallbackPolicy(
    new Microsoft.AspNetCore.Authorization.AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());

builder.Services.AddTrustedProxies(builder.Configuration);
builder.Services.AddTrafficLimits(builder.Configuration);

var app = builder.Build();

app.UseForwardedHeaders();
app.UseRequestLogging();
app.UseSecurityHeaders();
app.UseExceptionHandler();
app.UseStatusCodePages();
if (!isLocal)
{
    app.UseHsts();
    app.UseHttpsRedirection();
}

app.UseRouting();
app.UseClientHeaderCheck();
app.UseAuthentication();

// After authentication, because signed-in people are counted by account.
app.UseRateLimiter();
app.UseAuthorization();

app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false }).AllowAnonymous();
app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = check => check.Tags.Contains("ready") })
    .AllowAnonymous();
if (isLocal)
{
    app.MapOpenApi().AllowAnonymous();
}

var api = app.MapGroup("/api/v1");
api.MapAuth();
api.MapOrganizations();
api.MapUsage();
api.MapProjects();
api.MapDesignAssets();
api.MapAnalysis();
api.MapRequirements();
api.MapBlueprints();
api.MapGeneration();
api.MapCode();

// "migrate" is a deployment step of its own, so that the running API needs no rights to change tables.
var isMigration = args.Contains("migrate");
if (isMigration || app.Configuration.GetValue("Database:MigrateOnStartup", false))
{
    await using var scope = app.Services.CreateAsyncScope();
    await scope.ServiceProvider.GetRequiredService<VilcoDbContext>().Database.MigrateAsync();
}

if (isMigration)
{
    return;
}

await app.RunAsync();

public partial class Program;
