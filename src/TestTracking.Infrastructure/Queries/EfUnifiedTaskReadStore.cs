using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using TestTracking.Application.Queries;
using TestTracking.Domain;
using TestTracking.Infrastructure.Persistence;

namespace TestTracking.Infrastructure.Queries;

/// <summary>
/// Batches the current local and published TFS reads into a single adapter call.
/// The application layer only sees <see cref="UnifiedTaskRow"/> values.
/// </summary>
public sealed class EfUnifiedTaskReadStore : IUnifiedTaskReadStore, IUnifiedTaskRecycleBinReadStore
{
    private readonly IDbContextFactory<TrackingDbContext> _contextFactory;

    public EfUnifiedTaskReadStore(IDbContextFactory<TrackingDbContext> contextFactory)
    {
        _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
    }

    public async Task<IReadOnlyList<UnifiedTaskRow>> ReadAsync(CancellationToken cancellationToken = default)
        => await ReadCoreAsync(includeDeleted: false, cancellationToken).ConfigureAwait(false);

    public async Task<IReadOnlyList<UnifiedTaskRow>> ReadRecycleBinAsync(CancellationToken cancellationToken = default)
        => await ReadCoreAsync(includeDeleted: true, cancellationToken).ConfigureAwait(false);

    private async Task<IReadOnlyList<UnifiedTaskRow>> ReadCoreAsync(bool includeDeleted, CancellationToken cancellationToken)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        IQueryable<LocalTaskEntity> localQuery = context.LocalTasks.AsNoTracking().Include(value => value.Tags);
        if (includeDeleted)
        {
            localQuery = localQuery.IgnoreQueryFilters().Where(value => value.IsDeleted);
        }

        var locals = await localQuery.ToListAsync(cancellationToken).ConfigureAwait(false);
        var projects = await context.Projects.AsNoTracking().ToDictionaryAsync(value => value.ProjectId, cancellationToken).ConfigureAwait(false);
        var users = await context.TrackedUsers.AsNoTracking().ToDictionaryAsync(value => value.ImmutableId, StringComparer.OrdinalIgnoreCase, cancellationToken).ConfigureAwait(false);
        var extensions = await context.StoryExtensions.AsNoTracking().Include(value => value.Tags).ToListAsync(cancellationToken).ConfigureAwait(false);

        var rows = new List<UnifiedTaskRow>(locals.Count);
        rows.AddRange(locals.Select(local => ToLocalRow(local, projects, users)));

        if (includeDeleted)
        {
            return rows;
        }

        var snapshot = await context.PublishedSnapshots.AsNoTracking()
            .Where(value => value.IsCurrent)
            .OrderByDescending(value => value.PublishedAt)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        if (snapshot is null)
        {
            return rows;
        }

        var stories = await context.PublishedStories.AsNoTracking()
            .Where(value => value.SnapshotId == snapshot.SnapshotId)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var links = await context.PublishedStoryTestCaseLinks.AsNoTracking()
            .Where(value => value.SnapshotId == snapshot.SnapshotId)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var results = await context.PublishedTestResults.AsNoTracking()
            .Where(value => value.SnapshotId == snapshot.SnapshotId)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var stateMappings = await context.StateMappings.AsNoTracking()
            .Where(value => value.ConfigVersion == snapshot.ConfigVersion)
            .ToDictionaryAsync(value => value.TfsState, StringComparer.OrdinalIgnoreCase, cancellationToken)
            .ConfigureAwait(false);
        var configuredPlans = ParsePlanIds(snapshot.ConfiguredPlanIdsJson);
        var extensionsByKey = extensions.ToDictionary(value => (value.CollectionId, value.ProjectId, value.WorkItemId));
        var linksByStory = links.GroupBy(value => (value.StoryCollectionId, value.StoryProjectId, value.StoryWorkItemId))
            .ToDictionary(group => group.Key, group => group.ToArray());
        var resultsByCase = results.GroupBy(value => (value.CollectionId, value.ProjectId, value.TestCaseId))
            .ToDictionary(group => group.Key, group => group.ToArray());

        foreach (var story in stories)
        {
            var key = TfsStableKey.Create(story.CollectionId, story.ProjectId, story.WorkItemId);
            extensionsByKey.TryGetValue((story.CollectionId, story.ProjectId, story.WorkItemId), out var extension);
            stateMappings.TryGetValue(story.State ?? string.Empty, out var mapping);
            var summary = BuildSummary(key, linksByStory, resultsByCase, configuredPlans);
            rows.Add(ToTfsRow(story, extension, mapping?.WorkStatus, mapping is null, summary, projects, users));
        }

        return rows;
    }

    private static UnifiedTaskRow ToLocalRow(
        LocalTaskEntity value,
        IReadOnlyDictionary<Guid, ProjectEntity> projects,
        IReadOnlyDictionary<string, TrackedUserEntity> users)
    {
        users.TryGetValue(value.TestOwnerId, out var owner);
        var project = value.ProjectId is { } projectId && projects.TryGetValue(projectId, out var foundProject)
            ? foundProject
            : null;
        return new UnifiedTaskRow
        {
            Source = TaskSource.Local,
            StableId = value.Id.ToString("D"),
            Title = value.Title,
            ProjectId = value.ProjectId,
            ProjectName = project?.Name,
            TestOwnerId = value.TestOwnerId,
            TestOwnerName = owner?.DisplayName,
            TestOwnerIsActive = owner?.IsActive,
            Status = value.Status,
            PercentComplete = value.PercentComplete,
            PlannedStart = value.PlannedStart,
            PlannedEnd = value.PlannedEnd,
            CompletedAt = value.CompletedAt,
            LastHumanUpdatedAt = value.LastHumanUpdatedAt,
            Priority = value.Priority,
            Tags = value.Tags.Select(tag => tag.Name).ToArray(),
            Notes = value.Notes,
            BlockReason = value.CurrentBlockReason,
            RowVersion = value.RowVersion.ToArray(),
            IsDeleted = value.IsDeleted,
            LinkedStoryCollectionId = value.LinkedStoryCollectionId,
            LinkedStoryProjectId = value.LinkedStoryProjectId,
            LinkedStoryWorkItemId = value.LinkedStoryWorkItemId,
        };
    }

    private static UnifiedTaskRow ToTfsRow(
        PublishedStoryEntity story,
        StoryExtensionEntity? extension,
        WorkStatus? status,
        bool unmapped,
        TfsTestSummaryDto summary,
        IReadOnlyDictionary<Guid, ProjectEntity> projects,
        IReadOnlyDictionary<string, TrackedUserEntity> users)
    {
        projects.TryGetValue(story.ProjectId, out var project);
        var ownerId = extension?.TestOwnerId;
        users.TryGetValue(ownerId ?? string.Empty, out var owner);
        var fields = ParseFields(story.FieldsJson);
        var plannedStart = story.IterationStartDate ?? ParseDate(fields, "System.StartDate", "Microsoft.VSTS.Scheduling.StartDate");
        var plannedEnd = story.IterationFinishDate ?? ParseDate(fields, "System.FinishDate", "Microsoft.VSTS.Scheduling.FinishDate");
        var percent = ParseInt(fields, "Microsoft.VSTS.Scheduling.PercentComplete", "PercentComplete");
        var priority = ParseInt(fields, "Microsoft.VSTS.Common.Priority", "Priority");
        return new UnifiedTaskRow
        {
            Source = TaskSource.Tfs,
            StableId = $"{story.CollectionId:D}:{story.ProjectId:D}:{story.WorkItemId}",
            Title = story.Title ?? string.Empty,
            ProjectId = story.ProjectId,
            ProjectName = project?.Name,
            TestOwnerId = ownerId,
            TestOwnerName = owner?.DisplayName,
            TestOwnerIsActive = owner?.IsActive,
            Status = status,
            IsStateUnmapped = unmapped,
            PercentComplete = percent,
            PlannedStart = plannedStart,
            PlannedEnd = plannedEnd,
            CompletedAt = story.EnteredMappedCompletedAt,
            LastHumanUpdatedAt = story.ChangedDate,
            ChangedAt = story.ChangedDate,
            Priority = priority,
            Tags = extension?.Tags.Select(tag => tag.Name).ToArray() ?? [],
            Notes = extension?.Notes,
            TfsTestSummary = summary,
            IsHistorical = story.IsHistorical,
            // TFS rows are edited through their story extension.  The extension
            // token is therefore the only concurrency token exposed to the
            // application; a snapshot identifier is not an edit token.
            RowVersion = extension?.RowVersion?.ToArray() ?? [],
        };
    }

    private static TfsTestSummaryDto BuildSummary(
        TfsStableKey storyKey,
        IReadOnlyDictionary<(Guid CollectionId, Guid ProjectId, int WorkItemId), PublishedStoryTestCaseLinkEntity[]> linksByStory,
        IReadOnlyDictionary<(Guid CollectionId, Guid ProjectId, int TestCaseId), PublishedTestResultEntity[]> resultsByCase,
        IReadOnlySet<int> configuredPlans)
    {
        if (!linksByStory.TryGetValue((storyKey.CollectionId, storyKey.ProjectId, storyKey.WorkItemId), out var links))
        {
            return TfsTestSummaryDto.Empty;
        }

        var testCases = links.Select(value => TfsStableKey.Create(value.TestCaseCollectionId, value.TestCaseProjectId, value.TestCaseWorkItemId)).Distinct().ToArray();
        var latest = new Dictionary<TfsStableKey, PublishedTestResultEntity>();
        foreach (var testCase in testCases)
        {
            if (!resultsByCase.TryGetValue((testCase.CollectionId, testCase.ProjectId, testCase.WorkItemId), out var caseResults)) continue;
            foreach (var result in caseResults.Where(value => configuredPlans.Contains(value.PlanId) && value.CompletedDate is not null))
            {
                if (!latest.TryGetValue(testCase, out var current) || result.CompletedDate > current.CompletedDate ||
                    result.CompletedDate == current.CompletedDate && result.ResultId > current.ResultId) latest[testCase] = result;
            }
        }

        var passed = latest.Values.Count(value => string.Equals(value.Outcome, nameof(TestOutcome.Passed), StringComparison.OrdinalIgnoreCase));
        var failed = latest.Values.Count(value => string.Equals(value.Outcome, nameof(TestOutcome.Failed), StringComparison.OrdinalIgnoreCase));
        var blocked = latest.Values.Count(value => string.Equals(value.Outcome, nameof(TestOutcome.Blocked), StringComparison.OrdinalIgnoreCase));
        var executed = latest.Values.Count(value => value.Outcome is not nameof(TestOutcome.NotRun) and not nameof(TestOutcome.Paused) and not nameof(TestOutcome.Unspecified));
        return new TfsTestSummaryDto(testCases.Length, executed, passed, failed, blocked, testCases.Length - executed, executed == 0 ? null : decimal.Divide(passed, executed));
    }

    private static IReadOnlyDictionary<string, JsonElement> ParseFields(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(string.IsNullOrWhiteSpace(json) ? "{}" : json);
            return document.RootElement.ValueKind == JsonValueKind.Object
                ? document.RootElement.EnumerateObject().ToDictionary(value => value.Name, value => value.Value.Clone(), StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        }
        catch (JsonException)
        {
            return new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        }
    }

    private static DateOnly? ParseDate(IReadOnlyDictionary<string, JsonElement> fields, params string[] names)
    {
        foreach (var name in names)
        {
            if (fields.TryGetValue(name, out var value) && value.ValueKind == JsonValueKind.String && DateOnly.TryParse(value.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)) return date;
        }
        return null;
    }

    private static int? ParseInt(IReadOnlyDictionary<string, JsonElement> fields, params string[] names)
    {
        foreach (var name in names)
        {
            if (!fields.TryGetValue(name, out var value)) continue;
            if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number)) return number;
            if (value.ValueKind == JsonValueKind.String && int.TryParse(value.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out number)) return number;
        }
        return null;
    }

    private static IReadOnlySet<int> ParsePlanIds(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<HashSet<int>>(string.IsNullOrWhiteSpace(json) ? "[]" : json) ?? [];
        }
        catch (JsonException)
        {
            return new HashSet<int>();
        }
    }
}

public sealed class EfUserDirectory : TestTracking.Application.Commands.IUserDirectory
{
    private readonly IDbContextFactory<TrackingDbContext> _factory;

    public EfUserDirectory(IDbContextFactory<TrackingDbContext> factory) => _factory = factory;

    public async Task<(string DisplayName, bool IsActive)?> FindAsync(string immutableId, CancellationToken cancellationToken = default)
    {
        await using var context = await _factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var user = await context.TrackedUsers.AsNoTracking().SingleOrDefaultAsync(value => value.ImmutableId == immutableId, cancellationToken).ConfigureAwait(false);
        return user is null ? null : (user.DisplayName, user.IsActive);
    }
}

public sealed class EfProjectDirectory : TestTracking.Application.Commands.IProjectDirectory
{
    private readonly IDbContextFactory<TrackingDbContext> _factory;

    public EfProjectDirectory(IDbContextFactory<TrackingDbContext> factory) => _factory = factory;

    public async Task<bool> ExistsAndIsActiveAsync(Guid projectId, CancellationToken cancellationToken = default)
    {
        await using var context = await _factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await context.Projects.AsNoTracking().AnyAsync(value => value.ProjectId == projectId && value.IsActive, cancellationToken).ConfigureAwait(false);
    }
}
