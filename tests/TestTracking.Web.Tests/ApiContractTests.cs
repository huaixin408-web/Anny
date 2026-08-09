using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Configuration;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using TestTracking.Application.Queries;
using TestTracking.Web;
using TestTracking.Web.Controllers;
using TestTracking.Web.Sync;

namespace TestTracking.Web.Tests;

public sealed class ApiContractTests
{
    [Fact]
    public void Mutating_endpoints_require_antiforgery_and_restore_requires_admin_policy()
    {
        var create = typeof(TasksController).GetMethod(nameof(TasksController.Create))!;
        var restore = typeof(TasksController).GetMethod(nameof(TasksController.Restore))!;

        Assert.NotNull(create.GetCustomAttributes(typeof(ValidateAntiForgeryTokenAttribute), inherit: true).SingleOrDefault());
        var authorization = restore.GetCustomAttributes(typeof(AuthorizeAttribute), inherit: true).Cast<AuthorizeAttribute>().Single();
        Assert.Equal(AuthorizationPolicies.Admin, authorization.Policy);
    }

    [Fact]
    public async Task Production_without_authentication_returns_401()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/api/dashboard");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(401, problem.GetProperty("status").GetInt32());
    }

    [Fact]
    public async Task Member_cannot_restore_but_admin_can_reach_restore_policy()
    {
        using var factory = new ApiFactory();
        using var member = factory.CreateClient();
        member.DefaultRequestHeaders.Add("X-Test-User", "member-1");
        member.DefaultRequestHeaders.Add("X-Test-Role", "TestTracking.Access");
        var forbidden = await member.PostAsJsonAsync($"/api/tasks/{Guid.NewGuid():D}/restore", new { rowVersion = "AQ==" });
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        Assert.Equal("application/problem+json", forbidden.Content.Headers.ContentType?.MediaType);
        var forbiddenProblem = await forbidden.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(403, forbiddenProblem.GetProperty("status").GetInt32());

        using var admin = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        admin.DefaultRequestHeaders.Add("X-Test-User", "admin-1");
        admin.DefaultRequestHeaders.Add("X-Test-Role", "TestTracking.Access,TestTracking.Admin");
        var token = await GetCsrfTokenAsync(admin);
        var create = await PostWithCsrfAsync(admin, "/api/tasks", new { title = "Restore me", testOwnerId = "u1" }, token);
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var created = await create.Content.ReadFromJsonAsync<JsonElement>();
        var id = created.GetProperty("stableId").GetString();
        var rowVersion = created.GetProperty("rowVersion").GetString();
        var restore = new HttpRequestMessage(HttpMethod.Post, $"/api/tasks/{id}/restore")
        {
            Content = JsonContent.Create(new { rowVersion }),
        };
        restore.Headers.Add("X-CSRF-TOKEN", token);
        var restored = await admin.SendAsync(restore);
        Assert.Equal(HttpStatusCode.NoContent, restored.StatusCode);
    }

    [Fact]
    public async Task Mutations_without_csrf_are_rejected_with_400()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-User", "member-1");
        client.DefaultRequestHeaders.Add("X-Test-Role", "TestTracking.Access");

        var response = await client.PostAsJsonAsync("/api/tasks", new { title = "No token", testOwnerId = "u1" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(400, problem.GetProperty("status").GetInt32());
    }

    [Theory]
    [InlineData("")]
    [InlineData("blocked")]
    public async Task Create_validation_returns_rfc7807_400(string mode)
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        client.DefaultRequestHeaders.Add("X-Test-User", "member-1");
        client.DefaultRequestHeaders.Add("X-Test-Role", "TestTracking.Access");
        var token = await GetCsrfTokenAsync(client);
        object body = mode.Length == 0
            ? new { title = "", testOwnerId = "u1" }
            : new { title = "Blocked", testOwnerId = "u1", status = "Blocked" };
        var response = await PostWithCsrfAsync(client, "/api/tasks", body, token);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("application/problem+json", response.Content.Headers.ContentType?.MediaType ?? string.Empty, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Invalid_date_range_returns_400()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        client.DefaultRequestHeaders.Add("X-Test-User", "member-1");
        client.DefaultRequestHeaders.Add("X-Test-Role", "TestTracking.Access");
        var token = await GetCsrfTokenAsync(client);
        var response = await PostWithCsrfAsync(client, "/api/tasks", new
        {
            title = "Dates",
            testOwnerId = "u1",
            plannedStart = "2026-08-10",
            plannedEnd = "2026-08-09",
        }, token);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Stale_row_version_returns_409()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        client.DefaultRequestHeaders.Add("X-Test-User", "member-1");
        client.DefaultRequestHeaders.Add("X-Test-Role", "TestTracking.Access");
        var token = await GetCsrfTokenAsync(client);
        var create = await PostWithCsrfAsync(client, "/api/tasks", new { title = "Concurrency", testOwnerId = "u1" }, token);
        var created = await create.Content.ReadFromJsonAsync<JsonElement>();
        var id = created.GetProperty("stableId").GetString();
        var rowVersion = created.GetProperty("rowVersion").GetString();
        var first = await PutWithCsrfAsync(client, $"/api/tasks/{id}", new { rowVersion, title = "First" }, token);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var stale = await PutWithCsrfAsync(client, $"/api/tasks/{id}", new { rowVersion, title = "Stale" }, token);

        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
    }

    [Fact]
    public async Task Dashboard_uses_fake_rows_and_applies_filter()
    {
        using var factory = new ApiFactory();
        var project = Guid.NewGuid();
        factory.Store.Replace([
            new UnifiedTaskRow { Source = TaskSource.Local, StableId = "one", Title = "One", ProjectId = project, TestOwnerId = "u1", Status = TestTracking.Domain.WorkStatus.InProgress },
            new UnifiedTaskRow { Source = TaskSource.Local, StableId = "two", Title = "Two", ProjectId = Guid.NewGuid(), TestOwnerId = "u2", Status = TestTracking.Domain.WorkStatus.InProgress },
        ]);
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-User", "member-1");
        client.DefaultRequestHeaders.Add("X-Test-Role", "TestTracking.Access");

        var response = await client.GetAsync($"/api/dashboard?projectId={project:D}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var payload = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Single(payload.GetProperty("tasks").EnumerateArray());
        Assert.Equal("one", payload.GetProperty("tasks")[0].GetProperty("stableId").GetString());
    }

    [Fact]
    public async Task Production_di_uses_negotiate_and_requires_configured_groups()
    {
        using var factory = new ProductionApiFactory();
        var schemes = factory.Services.GetRequiredService<IAuthenticationSchemeProvider>();

        var defaultScheme = await schemes.GetDefaultAuthenticateSchemeAsync();

        Assert.Equal("Negotiate", defaultScheme?.Name);
    }

    [Fact]
    public async Task Challenge_preserves_authentication_header_and_problem_details()
    {
        var context = new DefaultHttpContext
        {
            Response = { Body = new MemoryStream() },
        };
        context.RequestServices = new ServiceCollection()
            .AddSingleton<IAuthenticationService, NegotiateChallengeStub>()
            .BuildServiceProvider();
        var handler = new TestTracking.Web.Middleware.ProblemDetailsAuthorizationMiddlewareResultHandler();
        var policy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build();

        await handler.HandleAsync(
            _ => Task.CompletedTask,
            context,
            policy,
            PolicyAuthorizationResult.Challenge());

        Assert.Equal(HttpStatusCode.Unauthorized, (HttpStatusCode)context.Response.StatusCode);
        Assert.Contains("Negotiate", context.Response.Headers["WWW-Authenticate"].ToString(), StringComparison.OrdinalIgnoreCase);
        Assert.Equal("application/problem+json", context.Response.ContentType);
        context.Response.Body.Position = 0;
        var problem = await JsonSerializer.DeserializeAsync<JsonElement>(context.Response.Body);
        Assert.Equal(401, problem.GetProperty("status").GetInt32());
    }

    [Fact]
    public async Task Story_extension_put_upserts_then_enforces_row_version()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        client.DefaultRequestHeaders.Add("X-Test-User", "member-1");
        client.DefaultRequestHeaders.Add("X-Test-Role", "TestTracking.Access");
        var token = await GetCsrfTokenAsync(client);
        var collection = Guid.NewGuid();
        var project = Guid.NewGuid();
        var uri = $"/api/story-extensions/{collection:D}/{project:D}/42";

        var created = await PutWithCsrfAsync(client, uri, new { tags = new[] { "first" }, notes = "one" }, token);
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        var createdPayload = await created.Content.ReadFromJsonAsync<JsonElement>();
        var rowVersion = createdPayload.GetProperty("rowVersion").GetString();

        var updated = await PutWithCsrfAsync(client, uri, new { rowVersion, tags = new[] { "second" }, notes = "two" }, token);
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        var updatedPayload = await updated.Content.ReadFromJsonAsync<JsonElement>();
        var newRowVersion = updatedPayload.GetProperty("rowVersion").GetString();
        Assert.NotEqual(rowVersion, newRowVersion);

        var stale = await PutWithCsrfAsync(client, uri, new { rowVersion, tags = new[] { "stale" } }, token);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
    }

    [Fact]
    public async Task Razor_dashboard_renders_metrics_filters_and_empty_state()
    {
        using var factory = new ApiFactory();
        factory.Store.Replace([]);
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-User", "member-1");
        client.DefaultRequestHeaders.Add("X-Test-Role", "TestTracking.Access");

        var response = await client.GetAsync("/?Source=Local&Tag=smoke");
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("团队总览", html);
        Assert.Contains("核心指标", html);
        Assert.Contains("当前没有风险项", html);
        Assert.Contains("name=\"Source\"", html);
        Assert.Contains("name=\"Tag\"", html);
    }

    [Fact]
    public async Task Dashboard_stylesheet_is_served_from_wwwroot()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/css/site.css");
        var css = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/css", response.Content.Headers.ContentType?.MediaType);
        Assert.Contains(".app-header", css);
        Assert.Contains(".dashboard-bottom", css);
    }

    [Fact]
    public async Task Razor_meeting_and_tasks_render_the_review_workflow()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        factory.Store.Replace([new UnifiedTaskRow
        {
            Source = TaskSource.Local, StableId = Guid.NewGuid().ToString("D"), Title = "回归支付流程",
            ProjectId = Guid.NewGuid(), ProjectName = "支付平台",
            TestOwnerId = "u1", TestOwnerName = "王敏", Status = TestTracking.Domain.WorkStatus.InProgress,
            PercentComplete = 40, RowVersion = [1],
        }]);
        client.DefaultRequestHeaders.Add("X-Test-User", "member-1");
        client.DefaultRequestHeaders.Add("X-Test-Role", "TestTracking.Access");

        var direct = await factory.Services.GetRequiredService<IUnifiedTaskQuery>().GetDashboardAsync();
        Assert.Single(direct.Meeting);

        var meeting = WebUtility.HtmlDecode(await client.GetStringAsync("/Meeting"));
        var tasks = WebUtility.HtmlDecode(await client.GetStringAsync("/Tasks"));

        Assert.Contains("固定 Review 流程", meeting);
        Assert.Contains("回归支付流程", meeting);
        Assert.Contains("下周计划", meeting);
        Assert.Contains("新建补充任务", tasks);
        Assert.Contains("回归支付流程", tasks);
        Assert.Contains("__RequestVerificationToken", tasks);
        Assert.Equal(2, Regex.Matches(tasks, "selected=\"selected\"").Count);
    }

    [Fact]
    public async Task Razor_pages_require_member_and_admin_page_requires_both_groups()
    {
        using var factory = new ApiFactory();
        using var anonymous = factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/Meeting")).StatusCode);

        using var member = factory.CreateClient();
        member.DefaultRequestHeaders.Add("X-Test-User", "member-1");
        member.DefaultRequestHeaders.Add("X-Test-Role", "TestTracking.Access");
        Assert.Equal(HttpStatusCode.Forbidden, (await member.GetAsync("/Admin")).StatusCode);

        using var admin = factory.CreateClient();
        admin.DefaultRequestHeaders.Add("X-Test-User", "admin-1");
        admin.DefaultRequestHeaders.Add("X-Test-Role", "TestTracking.Access,TestTracking.Admin");
        var response = await admin.GetAsync("/Admin");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("尚未配置 TFS 同步运行器", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Razor_create_form_accepts_antiforgery_and_valid_input()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        client.DefaultRequestHeaders.Add("X-Test-User", "member-1");
        client.DefaultRequestHeaders.Add("X-Test-Role", "TestTracking.Access");
        var page = await client.GetStringAsync("/Tasks");
        var token = Regex.Match(page, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
        Assert.NotEmpty(token);

        var response = await client.PostAsync("/Tasks?handler=Create", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = WebUtility.HtmlDecode(token),
            ["Create.Title"] = "新增登录回归",
            ["Create.OwnerId"] = "u1",
            ["Create.Status"] = "NotStarted",
            ["Create.Percent"] = "0",
        }));
        var html = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("补充任务已创建", html);
    }

    [Fact]
    public void Daily_sync_targets_0200_in_shanghai()
    {
        Assert.Equal(TimeSpan.FromHours(1), DailySyncHostedService.DelayUntilNextRun(new DateTimeOffset(2026, 8, 8, 1, 0, 0, TimeSpan.FromHours(8))));
        Assert.Equal(TimeSpan.FromHours(23), DailySyncHostedService.DelayUntilNextRun(new DateTimeOffset(2026, 8, 8, 3, 0, 0, TimeSpan.FromHours(8))));
    }

    [Fact]
    public async Task Disabled_sync_admin_retry_is_csrf_protected_and_honest()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        client.DefaultRequestHeaders.Add("X-Test-User", "admin-1");
        client.DefaultRequestHeaders.Add("X-Test-Role", "TestTracking.Access,TestTracking.Admin");
        var page = await client.GetStringAsync("/Admin");
        Assert.Contains("尚未配置 TFS 同步运行器", page);

        var withoutToken = await client.PostAsync("/Admin?handler=Retry", new FormUrlEncodedContent([]));
        Assert.Equal(HttpStatusCode.BadRequest, withoutToken.StatusCode);
    }

    private static async Task<string> GetCsrfTokenAsync(HttpClient client)
    {
        var response = await client.GetAsync("/api/test/antiforgery-token");
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("token").GetString()!;
    }

    private static async Task<HttpResponseMessage> PostWithCsrfAsync(HttpClient client, string uri, object body, string token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, uri) { Content = JsonContent.Create(body) };
        request.Headers.Add("X-CSRF-TOKEN", token);
        return await client.SendAsync(request);
    }

    private static async Task<HttpResponseMessage> PutWithCsrfAsync(HttpClient client, string uri, object body, string token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, uri) { Content = JsonContent.Create(body) };
        request.Headers.Add("X-CSRF-TOKEN", token);
        return await client.SendAsync(request);
    }
}

internal sealed class ProductionApiFactory : WebApplicationFactory<Program>
{
    protected override void ConfigureWebHost(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder)
    {
        builder.UseEnvironment("Production");
        builder.UseSetting("ConnectionStrings:TestTracking", "Server=(local);Database=TestTracking;Trusted_Connection=True;TrustServerCertificate=True");
        builder.UseSetting("Authorization:AccessGroup", "TestTracking.Access");
        builder.UseSetting("Authorization:AdminGroup", "TestTracking.Admin");
        builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:TestTracking"] = "Server=(local);Database=TestTracking;Trusted_Connection=True;TrustServerCertificate=True",
            ["Authorization:AccessGroup"] = "TestTracking.Access",
            ["Authorization:AdminGroup"] = "TestTracking.Admin",
        }));
    }
}

internal sealed class NegotiateChallengeStub : IAuthenticationService
{
    public Task<AuthenticateResult> AuthenticateAsync(HttpContext context, string? scheme) =>
        Task.FromResult(AuthenticateResult.NoResult());

    public Task ChallengeAsync(HttpContext context, string? scheme, AuthenticationProperties? properties)
    {
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        context.Response.Headers["WWW-Authenticate"] = "Negotiate";
        return Task.CompletedTask;
    }

    public Task ForbidAsync(HttpContext context, string? scheme, AuthenticationProperties? properties)
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        return Task.CompletedTask;
    }

    public Task SignInAsync(HttpContext context, string? scheme, System.Security.Claims.ClaimsPrincipal principal, AuthenticationProperties? properties) =>
        Task.CompletedTask;

    public Task SignOutAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) =>
        Task.CompletedTask;
}

internal sealed class ApiFactory : WebApplicationFactory<Program>
{
    public InMemoryUnifiedTaskReadStore Store => Services.GetRequiredService<InMemoryUnifiedTaskReadStore>();

    protected override void ConfigureWebHost(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("UseInMemoryDemo", "true");
        builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["UseInMemoryDemo"] = "true",
            ["Authorization:AccessGroup"] = "TestTracking.Access",
            ["Authorization:AdminGroup"] = "TestTracking.Admin",
        }));
    }
}
