using Microsoft.EntityFrameworkCore;
using TestTracking.Infrastructure.Persistence;
using TestTracking.Tfs;
using TestTracking.Domain;
using TestTracking.Application.Queries;
using System.Net;
using System.Net.Http;
using System.Text.Json;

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
    public string? Username { get; set; }
    public string? Password { get; set; }
    public string? Domain { get; set; }
    public string? SavedQueryFolder { get; set; }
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

public sealed class InMemorySyncRuntime : ISyncRuntime
{
    private readonly SyncCoordinator _coordinator;
    private readonly TfsSyncConfiguration _configuration;
    private readonly InMemorySyncSnapshotStore _store;
    private readonly InMemoryUnifiedTaskReadStore _readStore;
    private readonly SyncRuntimeOptions _options;
    private readonly SyncSourceStore _sourceStore;
    private readonly KanbanStore _kanbanStore;

    public InMemorySyncRuntime(SyncCoordinator coordinator, TfsSyncConfiguration configuration,
        InMemorySyncSnapshotStore store, InMemoryUnifiedTaskReadStore readStore, SyncRuntimeOptions options, SyncSourceStore sourceStore, KanbanStore kanbanStore)
    {
        _coordinator = coordinator;
        _configuration = configuration;
        _store = store;
        _readStore = readStore;
        _options = options;
        _sourceStore = sourceStore;
        _kanbanStore = kanbanStore;
    }

    public async Task<SyncRunResult?> RetryAsync(CancellationToken cancellationToken = default)
    {
        var result = await _coordinator.RetryAsync(_configuration, cancellationToken);
        if (result.IsPublished)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(_options.SavedQueryFolder))
                    await SyncFromSavedQueriesAsync(cancellationToken);
                else
                    await MaterializeSnapshotAsync(cancellationToken);
            }
            catch (Exception)
            {
                // Fallback: if saved query sync fails, use snapshot materialization
                await MaterializeSnapshotAsync(cancellationToken);
            }
        }
        return result;
    }

    private async Task SyncFromSavedQueriesAsync(CancellationToken cancellationToken)
    {
        await SyncAllSourcesAsync(cancellationToken);
    }

    /// <summary>Sync all configured sources (default + dynamic ones)</summary>
    public async Task SyncAllSourcesAsync(CancellationToken cancellationToken)
    {
        var allRows = new List<UnifiedTaskRow>();

        // Sync default source
        if (!string.IsNullOrWhiteSpace(_options.SavedQueryFolder))
        {
            var defaultRows = await FetchFromQueryFolderAsync(_options.BaseUrl, _options.Collection, _options.Project,
                _options.SavedQueryFolder, _options.Username, _options.Password, _options.Domain, cancellationToken);
            allRows.AddRange(defaultRows);
        }

        // Sync dynamic sources
        foreach (var source in _sourceStore.Sources)
        {
            var rows = await FetchFromQueryFolderAsync(_options.BaseUrl, _options.Collection, _options.Project,
                source.QueryFolderId, _options.Username, _options.Password, _options.Domain, cancellationToken);
            allRows.AddRange(rows);
        }

        // Keep existing local tasks, replace TFS data
        var existingLocal = _readStore.Rows.Where(r => r.Source == TaskSource.Local).ToList();
        existingLocal.AddRange(allRows);
        _readStore.Replace(existingLocal);

        // Set default Kanban "下板" for "已测试" tasks
        _kanbanStore.SetBulkByState(
            allRows.Select(r => (r.StableId, r.TfsState)),
            "已测试", "下板");
    }

    private async Task<List<UnifiedTaskRow>> FetchFromQueryFolderAsync(string baseUrl, string collection, string project,
        string queryFolderId, string? username, string? password, string? domain, CancellationToken cancellationToken)
    {
        var handler = new HttpClientHandler { AllowAutoRedirect = false };
        if (!string.IsNullOrWhiteSpace(username) && !string.IsNullOrWhiteSpace(password))
        {
            handler.Credentials = new NetworkCredential(username, password, domain ?? string.Empty);
            handler.UseDefaultCredentials = false;
        }
        else { handler.UseDefaultCredentials = true; }
        using var client = new HttpClient(handler);
        var url = baseUrl.TrimEnd('/');

        var folderUrl = $"{url}/{collection}/{project}/_apis/wit/queries/{queryFolderId}?api-version=6.0&$depth=2";
        using var folderResp = await client.GetAsync(folderUrl, cancellationToken);
        if (!folderResp.IsSuccessStatusCode) return [];

        using var folderDoc = await JsonDocument.ParseAsync(await folderResp.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
        var children = folderDoc.RootElement.GetProperty("children");

        var allWorkItemIds = new HashSet<int>();
        foreach (var child in children.EnumerateArray())
        {
            if (!child.TryGetProperty("hasChildren", out var hc) || !hc.GetBoolean()) continue;
            if (!child.TryGetProperty("children", out var subChildren)) continue;
            var firstQuery = subChildren.EnumerateArray().FirstOrDefault();
            if (firstQuery.ValueKind == JsonValueKind.Undefined) continue;
            var qId = firstQuery.GetProperty("id").GetString();
            if (string.IsNullOrEmpty(qId)) continue;

            var execUrl = $"{url}/{collection}/{project}/_apis/wit/wiql/{qId}?api-version=6.0";
            using var execResp = await client.GetAsync(execUrl, cancellationToken);
            if (!execResp.IsSuccessStatusCode) continue;
            using var execDoc = await JsonDocument.ParseAsync(await execResp.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
            var root = execDoc.RootElement;

            if (root.TryGetProperty("workItems", out var workItems))
                foreach (var wi in workItems.EnumerateArray())
                    if (wi.TryGetProperty("id", out var id)) allWorkItemIds.Add(id.GetInt32());
            if (root.TryGetProperty("workItemRelations", out var relations))
                foreach (var rel in relations.EnumerateArray())
                {
                    if (rel.TryGetProperty("target", out var target) && target.ValueKind == JsonValueKind.Object && target.TryGetProperty("id", out var tid))
                        allWorkItemIds.Add(tid.GetInt32());
                    if (rel.TryGetProperty("source", out var source) && source.ValueKind == JsonValueKind.Object && source.TryGetProperty("id", out var sid))
                        allWorkItemIds.Add(sid.GetInt32());
                }
        }

        if (allWorkItemIds.Count == 0) return [];

        var rows = new List<UnifiedTaskRow>();
        var collectionId = _options.CollectionId;
        var projectId = _options.ProjectId;

        foreach (var batch in allWorkItemIds.Chunk(200))
        {
            var batchUrl = $"{url}/{collection}/{project}/_apis/wit/workitemsbatch?api-version=6.0";
            var payload = JsonSerializer.Serialize(new { ids = batch, expand = "Relations" });
            using var batchResp = await client.PostAsync(batchUrl,
                new StringContent(payload, System.Text.Encoding.UTF8, "application/json"), cancellationToken);
            if (!batchResp.IsSuccessStatusCode) continue;
            using var batchDoc = await JsonDocument.ParseAsync(await batchResp.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
            if (!batchDoc.RootElement.TryGetProperty("value", out var values)) continue;

            foreach (var wi in values.EnumerateArray())
            {
                var wiId = wi.GetProperty("id").GetInt32();
                if (!wi.TryGetProperty("fields", out var fields)) continue;
                var workItemType = fields.TryGetProperty("System.WorkItemType", out var wit) ? wit.GetString() : null;
                if (workItemType is not ("用户故事" or "User Story")) continue;

                var title = fields.TryGetProperty("System.Title", out var t) ? t.GetString() ?? "" : "";
                var state = fields.TryGetProperty("System.State", out var s) ? s.GetString() : null;
                var iterationPath = fields.TryGetProperty("System.IterationPath", out var ip) ? ip.GetString() : null;
                var assignedTo = fields.TryGetProperty("System.AssignedTo", out var at2) && at2.TryGetProperty("displayName", out var dn) ? dn.GetString() : null;
                var testOwner = fields.TryGetProperty("Custom.TestOwner", out var to) && to.ValueKind == JsonValueKind.String ? to.GetString() : null;
                var changedDate = fields.TryGetProperty("System.ChangedDate", out var cd) && cd.ValueKind == JsonValueKind.String
                    ? (DateTimeOffset.TryParse(cd.GetString(), out var dto) ? dto : (DateTimeOffset?)null) : null;
                var priority = fields.TryGetProperty("Microsoft.VSTS.Common.Priority", out var pr) && pr.ValueKind == JsonValueKind.Number ? pr.GetInt32() : (int?)null;
                var tags = fields.TryGetProperty("System.Tags", out var tg) ? tg.GetString() : null;
                var storyPoints = fields.TryGetProperty("Microsoft.VSTS.Scheduling.StoryPoints", out var sp) && sp.ValueKind == JsonValueKind.Number ? (int)sp.GetDouble() : (int?)null;

                WorkStatus? status = null;
                var unmapped = false;
                if (state is not null)
                {
                    if (_options.StateMappings.TryGetValue(state, out var mapped)) status = mapped;
                    else unmapped = true;
                }

                var iterationDisplay = TrimIterationPath(iterationPath) ?? project;
                // Skip items without a version sub-path (e.g. root "Nezha" only)
                if (!iterationDisplay.Contains('/')) continue;
                var iterProjectId = DeterministicGuid(iterationDisplay);

                rows.Add(new UnifiedTaskRow
                {
                    Source = TaskSource.Tfs,
                    StableId = $"{collectionId:D}:{projectId:D}:{wiId}",
                    Title = title,
                    ProjectId = iterProjectId,
                    ProjectName = iterationDisplay,
                    TestOwnerId = testOwner,
                    TestOwnerName = testOwner ?? assignedTo,
                    Status = status,
                    IsStateUnmapped = unmapped,
                    TfsState = state,
                    PercentComplete = storyPoints,
                    LastHumanUpdatedAt = changedDate,
                    ChangedAt = changedDate,
                    Priority = priority,
                    Tags = string.IsNullOrWhiteSpace(tags) ? [] : tags.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
                    TfsTestSummary = TfsTestSummaryDto.Empty,
                });
            }
        }
        return rows;
    }

    private async Task MaterializeSnapshotAsync(CancellationToken cancellationToken)
    {
        var snapshot = await _store.GetCurrentAsync(cancellationToken);
        if (snapshot is null) return;

        var rows = new List<UnifiedTaskRow>();
        var configuredPlans = snapshot.ConfiguredPlans;

        // Build lookup tables for test results
        var linksByStory = snapshot.Links
            .GroupBy(l => l.StoryKey)
            .ToDictionary(g => g.Key, g => g.ToArray());

        var resultsByCase = snapshot.Results
            .GroupBy(r => r.TestCaseKey)
            .ToDictionary(g => g.Key, g => g.ToArray());

        foreach (var story in snapshot.Stories)
        {
            // Map TFS state to WorkStatus
            WorkStatus? status = null;
            var unmapped = false;
            if (story.State is not null)
            {
                if (_options.StateMappings.TryGetValue(story.State, out var mapped))
                    status = mapped;
                else
                    unmapped = true;
            }

            // Build test summary
            var summary = BuildSummary(story.Key, linksByStory, resultsByCase, configuredPlans);

            // Parse fields for dates, percent, priority
            var fields = story.Fields ?? new Dictionary<string, object?>();
            var plannedStart = story.IterationDates?.StartDate
                ?? TryParseDate(fields, "System.StartDate", "Microsoft.VSTS.Scheduling.StartDate");
            var plannedEnd = story.IterationDates?.FinishDate
                ?? TryParseDate(fields, "System.FinishDate", "Microsoft.VSTS.Scheduling.FinishDate");
            var percent = TryParseInt(fields, "Microsoft.VSTS.Scheduling.PercentComplete", "PercentComplete");
            var priority = TryParseInt(fields, "Microsoft.VSTS.Common.Priority", "Priority");

            rows.Add(new UnifiedTaskRow
            {
                Source = TaskSource.Tfs,
                StableId = $"{story.Key.CollectionId:D}:{story.Key.ProjectId:D}:{story.Key.WorkItemId}",
                Title = story.Title ?? string.Empty,
                ProjectId = story.Key.ProjectId,
                ProjectName = _options.Project,
                Status = status,
                IsStateUnmapped = unmapped,
                PercentComplete = percent,
                PlannedStart = plannedStart,
                PlannedEnd = plannedEnd,
                CompletedAt = story.EnteredMappedCompletedAt,
                LastHumanUpdatedAt = story.ChangedDate,
                ChangedAt = story.ChangedDate,
                Priority = priority,
                TfsTestSummary = summary,
                IsHistorical = story.IsHistorical,
            });
        }

        // Keep existing local tasks, replace TFS rows
        var existingLocal = _readStore.Rows.Where(r => r.Source == TaskSource.Local).ToList();
        existingLocal.AddRange(rows);
        _readStore.Replace(existingLocal);
    }

    private static TfsTestSummaryDto BuildSummary(
        TfsStableKey storyKey,
        IReadOnlyDictionary<TfsStableKey, StoryTestCaseLink[]> linksByStory,
        IReadOnlyDictionary<TfsStableKey, TfsTestResult[]> resultsByCase,
        IReadOnlySet<int> configuredPlans)
    {
        if (!linksByStory.TryGetValue(storyKey, out var links))
            return TfsTestSummaryDto.Empty;

        var testCases = links.Select(l => l.TestCaseKey).Distinct().ToArray();
        var latest = new Dictionary<TfsStableKey, TfsTestResult>();
        foreach (var tc in testCases)
        {
            if (!resultsByCase.TryGetValue(tc, out var results)) continue;
            foreach (var r in results.Where(r => configuredPlans.Count == 0 || configuredPlans.Contains(r.TestPlanId)))
            {
                if (!latest.TryGetValue(tc, out var cur) ||
                    r.CompletedDate > cur.CompletedDate ||
                    (r.CompletedDate == cur.CompletedDate && r.ResultId > cur.ResultId))
                    latest[tc] = r;
            }
        }

        var passed = latest.Values.Count(r => r.Outcome == TestOutcome.Passed);
        var failed = latest.Values.Count(r => r.Outcome == TestOutcome.Failed);
        var blocked = latest.Values.Count(r => r.Outcome == TestOutcome.Blocked);
        var executed = latest.Values.Count(r => r.Outcome is not TestOutcome.NotRun and not TestOutcome.Paused and not TestOutcome.Unspecified);
        return new TfsTestSummaryDto(testCases.Length, executed, passed, failed, blocked,
            testCases.Length - executed, executed == 0 ? null : decimal.Divide(passed, executed));
    }

    private static DateOnly? TryParseDate(IReadOnlyDictionary<string, object?> fields, params string[] names)
    {
        foreach (var name in names)
        {
            if (fields.TryGetValue(name, out var val) && val is string s && DateOnly.TryParse(s, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d))
                return d;
        }
        return null;
    }

    /// <summary>Trims iteration path to first two segments, e.g. "Nezha\V1.0\V1.0.0" -> "Nezha/V1.0"</summary>
    private static string? TrimIterationPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        var segments = path.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        var take = Math.Min(2, segments.Length);
        return string.Join('/', segments[..take]);
    }

    private static Guid DeterministicGuid(string input)
    {
        var bytes = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(input));
        return new Guid(bytes[..16]);
    }

    private static int? TryParseInt(IReadOnlyDictionary<string, object?> fields, params string[] names)
    {
        foreach (var name in names)
        {
            if (!fields.TryGetValue(name, out var val)) continue;
            if (val is int i) return i;
            if (val is long l) return (int)l;
            if (val is double dbl) return (int)dbl;
            if (val is string s && int.TryParse(s, out var parsed)) return parsed;
        }
        return null;
    }

    public Task<SyncHealthView> GetHealthAsync(CancellationToken cancellationToken = default)
    {
        var runs = _store.Runs;
        var last = runs.LastOrDefault();
        var success = runs.LastOrDefault(r => r.Status == SyncExecutionStatus.Succeeded);
        var counts = last?.Counts ?? (IReadOnlyDictionary<string, int>)new Dictionary<string, int>();
        return Task.FromResult(new SyncHealthView(
            true,
            last?.Status.ToString() ?? "等待首次同步",
            last?.AttemptedAt,
            success?.CompletedAt,
            last?.ConfigVersion ?? _configuration.ConfigVersion,
            last?.SanitizedError,
            counts,
            runs.Select(r => new SyncRunView(r.RunId, r.Status.ToString(), r.AttemptedAt, r.CompletedAt, r.ConfigVersion, r.SanitizedError)).ToArray()));
    }
}

public sealed class DailySyncHostedService(ISyncRuntime runtime, ILogger<DailySyncHostedService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Sync immediately on startup
        await Task.Delay(2000, stoppingToken);
        try { await runtime.RetryAsync(stoppingToken); }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
        catch (Exception exception) { logger.LogError(exception, "Initial TFS synchronization failed."); }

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

public sealed record SyncSource(string Name, string Url, string QueryFolderId);

public sealed class SyncSourceStore
{
    private readonly object _gate = new();
    private readonly List<SyncSource> _sources = [];

    public IReadOnlyList<SyncSource> Sources { get { lock (_gate) return _sources.ToArray(); } }

    public void Add(SyncSource source)
    {
        lock (_gate) _sources.Add(source);
    }

    public void Remove(string name)
    {
        lock (_gate) _sources.RemoveAll(s => s.Name == name);
    }
}

public sealed class KanbanStore
{
    private readonly object _gate = new();
    private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);

    public string? Get(string stableId)
    {
        lock (_gate) return _values.TryGetValue(stableId, out var v) ? v : null;
    }

    public void Set(string stableId, string? value)
    {
        lock (_gate)
        {
            if (string.IsNullOrWhiteSpace(value)) _values.Remove(stableId);
            else _values[stableId] = value;
        }
    }

    public void SetBulkByState(IEnumerable<(string StableId, string? TfsState)> items, string targetState, string kanbanValue)
    {
        lock (_gate)
        {
            foreach (var (id, state) in items)
            {
                if (string.Equals(state, targetState, StringComparison.OrdinalIgnoreCase) && !_values.ContainsKey(id))
                    _values[id] = kanbanValue;
            }
        }
    }
}

public sealed class TaskFieldStore
{
    private readonly object _gate = new();
    private readonly Dictionary<string, string> _requirement = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _developer = new(StringComparer.Ordinal);

    public string? GetRequirement(string stableId) { lock (_gate) return _requirement.TryGetValue(stableId, out var v) ? v : null; }
    public string? GetDeveloper(string stableId) { lock (_gate) return _developer.TryGetValue(stableId, out var v) ? v : null; }

    public void SetRequirement(string stableId, string? value)
    {
        lock (_gate) { if (string.IsNullOrWhiteSpace(value)) _requirement.Remove(stableId); else _requirement[stableId] = value; }
    }

    public void SetDeveloper(string stableId, string? value)
    {
        lock (_gate) { if (string.IsNullOrWhiteSpace(value)) _developer.Remove(stableId); else _developer[stableId] = value; }
    }

    private readonly Dictionary<string, string> _notes = new(StringComparer.Ordinal);
    public string? GetNotes(string stableId) { lock (_gate) return _notes.TryGetValue(stableId, out var v) ? v : null; }
    public void SetNotes(string stableId, string? value)
    {
        lock (_gate) { if (string.IsNullOrWhiteSpace(value)) _notes.Remove(stableId); else _notes[stableId] = value; }
    }

    public static readonly string[] RequirementOptions = ["Kevin", "Lucy", "Amber"];
    public static readonly string[] DeveloperOptions = ["Gary", "Daniel", "Derek", "Eaton", "Vivi"];
}
