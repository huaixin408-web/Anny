using Microsoft.EntityFrameworkCore;
using TestTracking.Infrastructure.Persistence;
using TestTracking.Tfs;
using TestTracking.Domain;

namespace TestTracking.Web.Sync;

public sealed class SyncRuntimeOptions
{
    public bool Enabled { get; set; }
    public string BaseUrl { get; set; } = string.Empty;
    public string Collection { get; set; } = string.Empty;
    public string Project { get; set; } = string.Empty;
    public Guid CollectionId { get; set; }
    public Guid ProjectId { get; set; }
    public Guid ConfigVersion { get; set; }
    public List<SyncScopeOption> Scopes { get; set; } = [];
    public List<int> TestPlanIds { get; set; } = [];
    public Dictionary<string, WorkStatus> StateMappings { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class SyncScopeOption
{
    public string Area { get; set; } = string.Empty;
    public string Iteration { get; set; } = string.Empty;
}

public sealed record SyncRunView(Guid RunId, string Status, DateTimeOffset AttemptedAt, DateTimeOffset? CompletedAt, Guid ConfigVersion, string? Error);

public sealed record SyncHealthView(bool Enabled, string Status, DateTimeOffset? LastAttempt, DateTimeOffset? LastSuccess,
    Guid? ConfigVersion, string? Error, IReadOnlyDictionary<string, int> Counts, IReadOnlyList<SyncRunView> Runs)
{
    public static SyncHealthView Disabled { get; } = new(false, "未启用", null, null, null, null, new Dictionary<string, int>(), []);
}

public interface ISyncRuntime
{
    Task<SyncRunResult?> RetryAsync(CancellationToken cancellationToken = default);
    Task<SyncHealthView> GetHealthAsync(CancellationToken cancellationToken = default);
}

public sealed class DisabledSyncRuntime : ISyncRuntime
{
    public Task<SyncRunResult?> RetryAsync(CancellationToken cancellationToken = default) => Task.FromResult<SyncRunResult?>(null);
    public Task<SyncHealthView> GetHealthAsync(CancellationToken cancellationToken = default) => Task.FromResult(SyncHealthView.Disabled);
}

public sealed class ConfiguredSyncRuntime : ISyncRuntime
{
    private readonly SyncCoordinator _coordinator;
    private readonly TfsSyncConfiguration _configuration;
    private readonly IDbContextFactory<TrackingDbContext> _contexts;
    private readonly SyncRuntimeOptions _options;

    public ConfiguredSyncRuntime(SyncCoordinator coordinator, TfsSyncConfiguration configuration,
        IDbContextFactory<TrackingDbContext> contexts, SyncRuntimeOptions options)
    { _coordinator = coordinator; _configuration = configuration; _contexts = contexts; _options = options; }

    public async Task<SyncRunResult?> RetryAsync(CancellationToken cancellationToken = default)
    {
        await EnsureConfigurationAsync(cancellationToken);
        return await _coordinator.RetryAsync(_configuration, cancellationToken);
    }

    public async Task<SyncHealthView> GetHealthAsync(CancellationToken cancellationToken = default)
    {
        await using var context = await _contexts.CreateDbContextAsync(cancellationToken);
        var runs = await context.SyncRuns.AsNoTracking().OrderByDescending(run => run.AttemptedAt).Take(20).ToArrayAsync(cancellationToken);
        var last = runs.FirstOrDefault();
        var success = await context.SyncRuns.AsNoTracking().Where(run => run.Status == SyncRunStatus.Succeeded)
            .OrderByDescending(run => run.CompletedAt).FirstOrDefaultAsync(cancellationToken);
        IReadOnlyDictionary<string, int> counts;
        try { counts = last is null ? new Dictionary<string, int>() : System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, int>>(last.Counts) ?? []; }
        catch (System.Text.Json.JsonException) { counts = new Dictionary<string, int>(); }
        return new SyncHealthView(true, last?.Status.ToString() ?? "等待首次同步", last?.AttemptedAt, success?.CompletedAt,
            last?.ConfigVersion ?? _configuration.ConfigVersion, last?.SanitizedError, counts,
            runs.Select(run => new SyncRunView(run.RunId, run.Status.ToString(), run.AttemptedAt, run.CompletedAt, run.ConfigVersion, run.SanitizedError)).ToArray());
    }

    private async Task EnsureConfigurationAsync(CancellationToken cancellationToken)
    {
        await using var context = await _contexts.CreateDbContextAsync(cancellationToken);
        if (await context.SyncConfigurations.AsNoTracking().AnyAsync(value => value.ConfigVersion == _configuration.ConfigVersion, cancellationToken)) return;
        var configurationId = _configuration.ConfigVersion;
        context.SyncConfigurations.Add(new SyncConfigurationEntity
        {
            Id = configurationId, ConfigVersion = _configuration.ConfigVersion, Name = $"TFS {_options.Project}",
            SecretReference = "windows-integrated", IsActive = true,
        });
        context.SyncScopes.AddRange(_configuration.Scopes.Select(scope => new SyncScopeEntity
        {
            Id = Guid.NewGuid(), ConfigurationId = configurationId, ConfigVersion = _configuration.ConfigVersion,
            CollectionId = scope.CollectionId, ProjectId = scope.ProjectId,
            ScopeNodeId = System.Text.Json.JsonSerializer.Serialize(new { scope.AreaPath, scope.IterationPath }),
        }));
        context.TestPlanSelections.AddRange(_configuration.TestPlans.Select(plan => new TestPlanSelectionEntity
        {
            Id = Guid.NewGuid(), ConfigurationId = configurationId, ConfigVersion = _configuration.ConfigVersion,
            CollectionId = plan.CollectionId, ProjectId = plan.ProjectId, PlanId = plan.PlanId,
        }));
        context.StateMappings.AddRange(_options.StateMappings.Select(mapping => new StateMappingEntity
        {
            Id = Guid.NewGuid(), ConfigurationId = configurationId, ConfigVersion = _configuration.ConfigVersion,
            TfsState = mapping.Key, WorkStatus = mapping.Value,
        }));
        if (!await context.Projects.AnyAsync(value => value.ProjectId == _options.ProjectId, cancellationToken))
        {
            context.Projects.Add(new ProjectEntity { ProjectId = _options.ProjectId, Name = _options.Project, IsActive = true });
        }
        try
        {
            await context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            await using var verification = await _contexts.CreateDbContextAsync(cancellationToken);
            if (!await verification.SyncConfigurations.AsNoTracking().AnyAsync(
                    value => value.ConfigVersion == _configuration.ConfigVersion, cancellationToken))
            {
                throw;
            }
        }
    }
}

public sealed class DailySyncHostedService(ISyncRuntime runtime, ILogger<DailySyncHostedService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var delay = DelayUntilNextRun(DateTimeOffset.UtcNow);
            await Task.Delay(delay, stoppingToken);
            try { await runtime.RetryAsync(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception exception) { logger.LogError(exception, "Scheduled TFS synchronization failed."); }
        }
    }

    public static TimeSpan DelayUntilNextRun(DateTimeOffset now)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Asia/Shanghai");
        var local = TimeZoneInfo.ConvertTime(now, zone);
        var nextLocal = new DateTimeOffset(local.Year, local.Month, local.Day, 2, 0, 0, local.Offset);
        if (nextLocal <= local) nextLocal = nextLocal.AddDays(1);
        return nextLocal.ToUniversalTime() - now.ToUniversalTime();
    }
}
