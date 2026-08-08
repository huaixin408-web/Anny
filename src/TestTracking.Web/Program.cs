using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Antiforgery;
using System.Text.Json.Serialization;
using TestTracking.Application.Commands;
using TestTracking.Application.Queries;
using TestTracking.Infrastructure.Commands;
using TestTracking.Infrastructure.Persistence;
using TestTracking.Infrastructure.Queries;
using TestTracking.Web;
using TestTracking.Web.Authentication;
using TestTracking.Web.Middleware;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddAuthentication("TestTrackingHeader")
    .AddScheme<AuthenticationSchemeOptions, HeaderAuthenticationHandler>("TestTrackingHeader", _ => { });
builder.Services.AddAuthorization(options =>
{
    options.AddPolicy(AuthorizationPolicies.Member, policy => policy.RequireAuthenticatedUser());
    options.AddPolicy(AuthorizationPolicies.Admin, policy => policy.RequireAuthenticatedUser().RequireRole("Admin"));
});
builder.Services.AddAntiforgery(options => options.HeaderName = "X-CSRF-TOKEN");
builder.Services.AddControllers().AddJsonOptions(options => options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddRazorPages();

var useInMemoryDemo = (builder.Environment.IsDevelopment() || builder.Environment.IsEnvironment("Testing")) &&
                      builder.Configuration.GetValue<bool>("UseInMemoryDemo");
if (useInMemoryDemo)
{
    builder.Services.AddSingleton<InMemoryUnifiedTaskReadStore>();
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

var app = builder.Build();
app.UseMiddleware<ExceptionProblemDetailsMiddleware>();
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
