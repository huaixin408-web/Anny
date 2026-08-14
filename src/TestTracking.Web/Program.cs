using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Negotiate;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using System.Text.Json;
using System.Text.Json.Serialization;
using TestTracking.Application.Commands;
using TestTracking.Application.Queries;
using TestTracking.Infrastructure.Commands;
using TestTracking.Infrastructure.Persistence;
using TestTracking.Infrastructure.Queries;
using TestTracking.Web;
using TestTracking.Web.Authentication;
using TestTracking.Web.Middleware;
using System.Net;
using TestTracking.Web.Sync;
using TestTracking.Tfs;

var builder = WebApplication.CreateBuilder(args);

var isDevelopmentOrTesting = builder.Environment.IsDevelopment() || builder.Environment.IsEnvironment("Testing");
var useInMemoryDemo = isDevelopmentOrTesting &&
                      builder.Configuration.GetValue<bool>("UseInMemoryDemo");
var accessGroup = builder.Configuration["Authorization:AccessGroup"];
var adminGroup = builder.Configuration["Authorization:AdminGroup"];
if (!useInMemoryDemo && (string.IsNullOrWhiteSpace(accessGroup) || string.IsNullOrWhiteSpace(adminGroup)))
{
    throw new InvalidOperationException(
        "Authorization:AccessGroup and Authorization:AdminGroup are required outside Development/Testing demo mode.");
}

accessGroup = string.IsNullOrWhiteSpace(accessGroup) ? "TestTracking.Access" : accessGroup.Trim();
adminGroup = string.IsNullOrWhiteSpace(adminGroup) ? "TestTracking.Admin" : adminGroup.Trim();

if (useInMemoryDemo)
{
    builder.Services.AddAuthentication("TestTrackingHeader")
        .AddScheme<AuthenticationSchemeOptions, HeaderAuthenticationHandler>("TestTrackingHeader", _ => { });
}
else
{
    builder.Services.AddAuthentication(NegotiateDefaults.AuthenticationScheme)
        .AddNegotiate();
}

builder.Services.AddSingleton<IAuthorizationHandler, AccessGroupAuthorizationHandler>();
builder.Services.AddSingleton<IAuthorizationMiddlewareResultHandler, ProblemDetailsAuthorizationMiddlewareResultHandler>();
builder.Services.AddAuthorization(options =>
{
    options.AddPolicy(AuthorizationPolicies.Member, policy =>
    {
        policy.RequireAuthenticatedUser();
        policy.AddRequirements(new AccessGroupRequirement(accessGroup));
    });
    options.AddPolicy(AuthorizationPolicies.Admin, policy =>
    {
        policy.RequireAuthenticatedUser();
        policy.AddRequirements(new AccessGroupRequirement(accessGroup), new AccessGroupRequirement(adminGroup));
    });
});
builder.Services.AddAntiforgery(options => options.HeaderName = "X-CSRF-TOKEN");
builder.Services.AddControllers().AddJsonOptions(options => options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddRazorPages(options =>
{
    options.Conventions.AuthorizeFolder("/", AuthorizationPolicies.Member);
    options.Conventions.AuthorizeFolder("/Admin", AuthorizationPolicies.Admin);
});

if (useInMemoryDemo)
{
    builder.Services.AddSingleton(_ => new InMemoryUnifiedTaskReadStore([]));
    builder.Services.AddSingleton<IUnifiedTaskReadStore>(services => services.GetRequiredService<InMemoryUnifiedTaskReadStore>());
    builder.Services.AddSingleton<InMemoryLocalTaskAggregateStore>();
    builder.Services.AddSingleton<ILocalTaskAggregateStore>(services => services.GetRequiredService<InMemoryLocalTaskAggregateStore>());
    builder.Services.AddSingleton<InMemoryStoryExtensionStore>();
    builder.Services.AddSingleton<IStoryExtensionStore>(services => services.GetRequiredService<InMemoryStoryExtensionStore>());
    builder.Services.AddSingleton<LocalTaskCommandService>();
    builder.Services.AddSingleton<StoryExtensionCommandService>();
}
else
{
    var connectionString = builder.Configuration.GetConnectionString("TestTracking");
    if (string.IsNullOrWhiteSpace(connectionString))
    {
        throw new InvalidOperationException("ConnectionStrings:TestTracking is required outside Development with UseInMemoryDemo=true.");
    }

    builder.Services.AddHttpContextAccessor();
    builder.Services.AddSingleton<ICurrentActorAccessor, HttpCurrentActorAccessor>();
    builder.Services.AddSingleton<IRequestContextAccessor, HttpRequestContextAccessor>();
    builder.Services.AddSingleton<ITimeProvider, SystemTimeProvider>();
    builder.Services.AddTrackingSqlServer(connectionString);
    builder.Services.AddSingleton<IUnifiedTaskReadStore, EfUnifiedTaskReadStore>();
    builder.Services.AddScoped<IUserDirectory, EfUserDirectory>();
    builder.Services.AddScoped<IProjectDirectory, EfProjectDirectory>();
    builder.Services.AddScoped<ILocalTaskAggregateStore, EfLocalTaskAggregateStore>();
    builder.Services.AddScoped<IStoryExtensionStore, EfStoryExtensionCommandStore>();
    builder.Services.AddScoped<LocalTaskCommandService>();
    builder.Services.AddScoped<StoryExtensionCommandService>();
}

builder.Services.AddSingleton<IUnifiedTaskQuery, UnifiedTaskQueryService>();

var syncOptions = builder.Configuration.GetSection("TfsSync").Get<SyncRuntimeOptions>() ?? new SyncRuntimeOptions();
if (!syncOptions.Enabled)
{
    builder.Services.AddSingleton<ISyncRuntime, DisabledSyncRuntime>();
}
else
{
    if (string.IsNullOrWhiteSpace(syncOptions.BaseUrl) || string.IsNullOrWhiteSpace(syncOptions.Collection) ||
        string.IsNullOrWhiteSpace(syncOptions.Project) || syncOptions.CollectionId == Guid.Empty || syncOptions.ProjectId == Guid.Empty ||
        syncOptions.ConfigVersion == Guid.Empty || syncOptions.Scopes.Count == 0 || syncOptions.StateMappings.Count == 0)
    {
        throw new InvalidOperationException("Enabled TfsSync requires connection values, IDs, at least one scope, and state mappings.");
    }

    var connection = new TfsConnectionOptions(syncOptions.BaseUrl, syncOptions.Collection, syncOptions.Project, secretReference: null);
    var scopes = syncOptions.Scopes.Select(scope => new TfsScope(syncOptions.CollectionId, syncOptions.ProjectId, scope.Area, scope.Iteration)).ToArray();
    var plans = syncOptions.TestPlanIds.Distinct().Select(plan => new TfsTestPlanSelection(plan, syncOptions.CollectionId, syncOptions.ProjectId)).ToArray();
    var configuration = new TfsSyncConfiguration(syncOptions.ConfigVersion, scopes, plans, syncOptions.StateMappings);

    NetworkCredential? credential = null;
    if (!string.IsNullOrWhiteSpace(syncOptions.Username) && !string.IsNullOrWhiteSpace(syncOptions.Password))
    {
        credential = string.IsNullOrWhiteSpace(syncOptions.Domain)
            ? new NetworkCredential(syncOptions.Username, syncOptions.Password)
            : new NetworkCredential(syncOptions.Username, syncOptions.Password, syncOptions.Domain);
    }

    builder.Services.AddSingleton(syncOptions);
    builder.Services.AddSingleton(configuration);
    builder.Services.AddSingleton<ITfsReadClient>(_ => TfsReadClient.Create(connection, credential: credential));

    if (useInMemoryDemo)
    {
        var memStore = new InMemorySyncSnapshotStore();
        builder.Services.AddSingleton(memStore);
        builder.Services.AddSingleton<ISyncSnapshotStore>(memStore);
        builder.Services.AddSingleton<ISyncLeaseProvider>(new InMemorySyncLeaseProvider());
        builder.Services.AddSingleton<SyncCoordinator>();
        builder.Services.AddSingleton<SyncSourceStore>();
        builder.Services.AddSingleton<KanbanStore>();
        builder.Services.AddSingleton<TaskFieldStore>();
        builder.Services.AddSingleton<ISyncRuntime, InMemorySyncRuntime>();
        builder.Services.AddHostedService<DailySyncHostedService>();
    }
    else
    {
        builder.Services.AddSingleton<ISyncSnapshotStore>(services => new EfSyncSnapshotStore(services.GetRequiredService<Microsoft.EntityFrameworkCore.IDbContextFactory<TrackingDbContext>>()));
        builder.Services.AddSingleton<ISyncLeaseProvider>(services => new SqlServerSyncLeaseProvider(services.GetRequiredService<Microsoft.EntityFrameworkCore.IDbContextFactory<TrackingDbContext>>()));
        builder.Services.AddSingleton<SyncCoordinator>();
        builder.Services.AddSingleton<ISyncRuntime, ConfiguredSyncRuntime>();
        builder.Services.AddHostedService<DailySyncHostedService>();
    }
}

var app = builder.Build();
app.UseMiddleware<ExceptionProblemDetailsMiddleware>();
app.UseStaticFiles();
app.UseStatusCodePages(async statusCodeContext =>
{
    var response = statusCodeContext.HttpContext.Response;
    if (response.StatusCode is not (StatusCodes.Status400BadRequest or StatusCodes.Status401Unauthorized or StatusCodes.Status403Forbidden) ||
        response.HasStarted ||
        response.ContentLength is not null ||
        !string.IsNullOrWhiteSpace(response.ContentType))
    {
        return;
    }

    var title = response.StatusCode switch
    {
        StatusCodes.Status401Unauthorized => "Unauthorized",
        StatusCodes.Status403Forbidden => "Forbidden",
        _ => "Bad request",
    };
    response.ContentType = "application/problem+json";
    var payload = JsonSerializer.Serialize(new
    {
        type = "about:blank",
        title,
        status = response.StatusCode,
        traceId = statusCodeContext.HttpContext.TraceIdentifier,
    });
    await response.WriteAsync(payload).ConfigureAwait(false);
});
app.UseRouting();
app.UseAuthentication();
app.UseAuthorization();
app.MapControllers();
app.MapRazorPages();
if (app.Environment.IsEnvironment("Testing"))
{
    app.MapGet("/api/test/antiforgery-token", (HttpContext context, IAntiforgery antiforgery) =>
    {
        var tokens = antiforgery.GetAndStoreTokens(context);
        return Results.Ok(new { token = tokens.RequestToken });
    });
}
app.Run();

public partial class Program
{
}
