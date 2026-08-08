using TestTracking.Domain;

namespace TestTracking.Application.Commands;

public sealed class LocalTaskCommandService
{
    private readonly ILocalTaskAggregateStore _store;
    private readonly IUserDirectory? _users;
    private readonly IProjectDirectory? _projects;
    private readonly Guid? _defaultProjectId;
    private readonly Func<DateTimeOffset> _clock;

    public LocalTaskCommandService(
        ILocalTaskAggregateStore store,
        IUserDirectory? users = null,
        IProjectDirectory? projects = null,
        Guid? defaultProjectId = null,
        Func<DateTimeOffset>? clock = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _users = users;
        _projects = projects;
        _defaultProjectId = defaultProjectId;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    public async Task<LocalTaskCommandResult> CreateAsync(
        CreateLocalTaskRequest request,
        Guid? id = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var now = request.Now ?? _clock();
        var owner = await RequireOwnerAsync(request.TestOwnerId, cancellationToken).ConfigureAwait(false);
        var linkedStory = request.LinkedStory;
        var projectId = linkedStory?.ProjectId ?? request.ProjectId ?? _defaultProjectId;
        if (projectId == Guid.Empty)
        {
            throw new InvalidCommandException("Project ID cannot be empty.");
        }

        if (request.ProjectId is { } requestedProject && linkedStory is not null && requestedProject != linkedStory.ProjectId)
        {
            throw new InvalidCommandException("A local task linked to a story must inherit that story's project.");
        }

        if (projectId is { } selectedProject)
        {
            await EnsureProjectAsync(selectedProject, cancellationToken).ConfigureAwait(false);
        }
        var task = LocalTask.Create(id ?? Guid.NewGuid(), request.Title, owner, projectId, now);
        if (request.Tags is not null) task.SetTags(request.Tags, now);
        if (request.Notes is not null) task.SetNotes(request.Notes, now);
        if (request.Priority is not null) task.SetPriority(request.Priority, now);
        if (request.PlannedStart is not null || request.PlannedEnd is not null)
        {
            task.SetSchedule(request.PlannedStart, request.PlannedEnd, now);
        }

        if (request.Percent is { } percent) task.SetPercentComplete(percent, now);
        if (request.Status is { } status && status != WorkStatus.NotStarted)
        {
            task.ChangeStatus(status, now, request.BlockReason);
        }

        if (linkedStory is not null) task.LinkStory(linkedStory, now);
        var rowVersion = await _store.AddAsync(task, cancellationToken).ConfigureAwait(false);
        return new LocalTaskCommandResult(task, rowVersion);
    }

    public async Task<LocalTaskCommandResult> UpdateAsync(
        Guid id,
        UpdateLocalTaskRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var expected = DecodeRowVersion(request.RowVersion);
        var task = await _store.GetAsync(id, includeDeleted: false, cancellationToken).ConfigureAwait(false)
            ?? throw new KeyNotFoundException($"Local task '{id}' was not found.");
        var now = request.Now ?? _clock();

        if (request.Title is not null) task.Rename(request.Title, now);
        if (request.TestOwnerId is not null)
        {
            var owner = await RequireOwnerAsync(request.TestOwnerId, cancellationToken).ConfigureAwait(false);
            task.AssignTestOwner(owner, now);
        }

        if (request.ProjectId is { } projectId && request.LinkedStory is { } linkedProject && projectId != linkedProject.ProjectId)
        {
            throw new InvalidCommandException("A linked story must inherit that story's project.");
        }

        if (request.ProjectId is { } independentProject && request.LinkedStory is null && independentProject != task.ProjectId)
        {
            throw new InvalidCommandException("A task's project cannot be changed after creation.");
        }

        if (request.Tags is not null) task.SetTags(request.Tags, now);
        if (request.Notes is not null) task.SetNotes(request.Notes, now);
        if (request.Priority is not null) task.SetPriority(request.Priority, now);
        if (request.PlannedStart is not null || request.PlannedEnd is not null)
        {
            task.SetSchedule(request.PlannedStart, request.PlannedEnd, now);
        }

        if (request.Status is { } status && status != task.Status)
        {
            task.ChangeStatus(status, now, request.BlockReason, request.ReusePreviousBlockReason);
        }
        else if (request.Status == WorkStatus.Blocked && request.BlockReason is not null)
        {
            task.ChangeStatus(WorkStatus.Blocked, now, request.BlockReason);
        }

        if (request.Percent is { } percent) task.SetPercentComplete(percent, now);
        if (request.LinkedStory is { } linked)
        {
            if (task.ProjectId is { } currentProject && linked.ProjectId != currentProject)
            {
                throw new InvalidCommandException("A linked story must belong to the task's project.");
            }

            task.LinkStory(linked, now);
        }
        else if (request.UnlinkStory)
        {
            task.UnlinkStory(now);
        }

        var rowVersion = await UpdateWithConflictTranslationAsync(task, expected, cancellationToken).ConfigureAwait(false);
        return new LocalTaskCommandResult(task, rowVersion);
    }

    public async Task<byte[]> SoftDeleteAsync(
        Guid id,
        string rowVersion,
        DateTimeOffset? deletedAt = null,
        CancellationToken cancellationToken = default)
    {
        try
        {
            return await _store.SoftDeleteAsync(id, DecodeRowVersion(rowVersion), deletedAt ?? _clock(), cancellationToken).ConfigureAwait(false);
        }
        catch (ApplicationConcurrencyException)
        {
            throw;
        }
    }

    public Task<byte[]> RestoreAsync(
        Guid id,
        string rowVersion,
        DateTimeOffset? restoredAt = null,
        CancellationToken cancellationToken = default) =>
        _store.RestoreAsync(id, DecodeRowVersion(rowVersion), restoredAt ?? _clock(), cancellationToken);

    private async Task<byte[]> UpdateWithConflictTranslationAsync(LocalTask task, byte[] expected, CancellationToken cancellationToken)
    {
        try
        {
            return await _store.UpdateAsync(task, expected, cancellationToken).ConfigureAwait(false);
        }
        catch (ApplicationConcurrencyException)
        {
            throw;
        }
    }

    private async Task<string> RequireOwnerAsync(string? ownerId, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(ownerId))
        {
            throw new InvalidCommandException("A local task requires a test owner.");
        }

        var normalized = ownerId.Trim();
        if (_users is not null)
        {
            var owner = await _users.FindAsync(normalized, cancellationToken).ConfigureAwait(false);
            if (owner is null || !owner.Value.IsActive)
            {
                throw new InvalidCommandException("The selected owner does not exist or is inactive.");
            }
        }

        return normalized;
    }

    private async Task EnsureProjectAsync(Guid projectId, CancellationToken cancellationToken)
    {
        if (_projects is not null && !await _projects.ExistsAndIsActiveAsync(projectId, cancellationToken).ConfigureAwait(false))
        {
            throw new InvalidCommandException("The selected project does not exist or is inactive.");
        }
    }

    internal static byte[] DecodeRowVersion(string rowVersion)
    {
        if (string.IsNullOrWhiteSpace(rowVersion))
        {
            throw new InvalidCommandException("A base64 row version is required.");
        }

        try
        {
            var decoded = Convert.FromBase64String(rowVersion);
            if (decoded.Length == 0) throw new FormatException();
            return decoded;
        }
        catch (FormatException exception)
        {
            throw new InvalidCommandException("Row version must be valid base64.") { Source = exception.Source };
        }
    }
}

public sealed class StoryExtensionCommandService
{
    private readonly IStoryExtensionStore _store;
    private readonly IUserDirectory? _users;
    private readonly Func<DateTimeOffset> _clock;

    public StoryExtensionCommandService(IStoryExtensionStore store, IUserDirectory? users = null, Func<DateTimeOffset>? clock = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _users = users;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    public async Task<StoryExtensionState> UpdateAsync(
        StoryExtensionKey key,
        UpdateStoryExtensionRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var current = await _store.GetAsync(key, cancellationToken).ConfigureAwait(false);
        var ownerId = await ValidateOwnerAsync(request.TestOwnerId, cancellationToken).ConfigureAwait(false);
        var updatedTags = current is null
            ? request.Tags is null ? Array.Empty<string>() : NormalizeTags(request.Tags)
            : request.Tags is null ? current.Tags : NormalizeTags(request.Tags);
        var updatedNotes = NormalizeOptionalText(request.Notes, 2000, "Notes");
        var updatedAt = request.Now ?? _clock();

        if (current is null)
        {
            if (!string.IsNullOrWhiteSpace(request.RowVersion))
            {
                throw new KeyNotFoundException($"Story extension '{key}' was not found.");
            }

            var created = new StoryExtensionState(key, ownerId, updatedTags, updatedNotes, updatedAt, []);
            var createdRowVersion = await _store.AddAsync(created, cancellationToken).ConfigureAwait(false);
            return created with { RowVersion = createdRowVersion };
        }

        var expected = LocalTaskCommandService.DecodeRowVersion(request.RowVersion ?? string.Empty);
        var updated = current with
        {
            TestOwnerId = ownerId,
            Tags = updatedTags,
            Notes = updatedNotes,
            LastHumanUpdatedAt = updatedAt,
        };
        var rowVersion = await _store.UpdateAsync(updated, expected, cancellationToken).ConfigureAwait(false);
        return updated with { RowVersion = rowVersion };
    }

    private async Task<string?> ValidateOwnerAsync(string? ownerId, CancellationToken cancellationToken)
    {
        if (ownerId is null)
        {
            return null;
        }

        if (string.IsNullOrWhiteSpace(ownerId) || ownerId.Trim().Length > 200)
        {
            throw new InvalidCommandException("Owner cannot be blank.");
        }

        var normalized = ownerId.Trim();
        if (_users is not null)
        {
            var owner = await _users.FindAsync(normalized, cancellationToken).ConfigureAwait(false);
            if (owner is null || !owner.Value.IsActive)
            {
                throw new InvalidCommandException("The selected owner does not exist or is inactive.");
            }
        }

        return normalized;
    }

    private static IReadOnlyList<string> NormalizeTags(IEnumerable<string> tags)
    {
        var values = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var tag in tags)
        {
            if (tag is null) throw new InvalidCommandException("Tag cannot be null.");
            var normalized = tag.Trim();
            if (normalized.Length is 0 or > 50) throw new InvalidCommandException("Each tag must contain 1 to 50 characters.");
            if (seen.Add(normalized)) values.Add(normalized);
        }

        if (values.Count > 20) throw new InvalidCommandException("A story extension can have at most 20 tags.");
        return values;
    }

    private static string? NormalizeOptionalText(string? value, int maximumLength, string name)
    {
        if (value is null) return null;
        var normalized = value.Trim();
        if (normalized.Length > maximumLength) throw new InvalidCommandException($"{name} cannot exceed {maximumLength} characters.");
        return normalized.Length == 0 ? null : normalized;
    }
}

public sealed class InMemoryStoryExtensionStore : IStoryExtensionStore
{
    private readonly object _gate = new();
    private readonly Dictionary<StoryExtensionKey, StoryExtensionState> _entries = [];
    private long _version;

    public Task<StoryExtensionState?> GetAsync(StoryExtensionKey key, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            return Task.FromResult(_entries.TryGetValue(key, out var state) ? state : null);
        }
    }

    public Task<byte[]> AddAsync(StoryExtensionState extension, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (_entries.ContainsKey(extension.Key)) throw new InvalidOperationException("Story extension already exists.");
            var version = NextVersion();
            _entries[extension.Key] = extension with { RowVersion = version };
            return Task.FromResult(version);
        }
    }

    public Task<byte[]> UpdateAsync(StoryExtensionState extension, byte[] expectedRowVersion, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (!_entries.TryGetValue(extension.Key, out var current)) throw new KeyNotFoundException();
            if (!current.RowVersion.AsSpan().SequenceEqual(expectedRowVersion)) throw new ApplicationConcurrencyException("StoryExtension", extension.Key.ToString());
            var version = NextVersion();
            _entries[extension.Key] = extension with { RowVersion = version };
            return Task.FromResult(version);
        }
    }

    private byte[] NextVersion() => BitConverter.GetBytes(++_version);
}
