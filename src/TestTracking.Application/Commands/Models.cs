using TestTracking.Domain;

namespace TestTracking.Application.Commands;

public sealed record CreateLocalTaskRequest(
    string Title,
    string? TestOwnerId,
    Guid? ProjectId,
    DateTimeOffset? Now = null,
    IReadOnlyCollection<string>? Tags = null,
    string? Notes = null,
    int? Priority = null,
    DateOnly? PlannedStart = null,
    DateOnly? PlannedEnd = null,
    int? Percent = null,
    WorkStatus? Status = null,
    string? BlockReason = null,
    TfsStableKey? LinkedStory = null);

public sealed record UpdateLocalTaskRequest(
    string RowVersion,
    string? Title = null,
    string? TestOwnerId = null,
    Guid? ProjectId = null,
    IReadOnlyCollection<string>? Tags = null,
    string? Notes = null,
    int? Priority = null,
    DateOnly? PlannedStart = null,
    DateOnly? PlannedEnd = null,
    int? Percent = null,
    WorkStatus? Status = null,
    string? BlockReason = null,
    bool ReusePreviousBlockReason = false,
    TfsStableKey? LinkedStory = null,
    bool UnlinkStory = false,
    DateTimeOffset? Now = null);

public sealed record UpdateStoryExtensionRequest(
    string? RowVersion,
    string? TestOwnerId,
    IReadOnlyCollection<string>? Tags,
    string? Notes,
    DateTimeOffset? Now = null);

public sealed record LocalTaskCommandResult(LocalTask Task, byte[] RowVersion);

public sealed record StoryExtensionKey(Guid CollectionId, Guid ProjectId, int WorkItemId)
{
    public TfsStableKey ToStableKey() => TfsStableKey.Create(CollectionId, ProjectId, WorkItemId);
}

public sealed record StoryExtensionState(
    StoryExtensionKey Key,
    string? TestOwnerId,
    IReadOnlyList<string> Tags,
    string? Notes,
    DateTimeOffset LastHumanUpdatedAt,
    byte[] RowVersion);

public sealed class ApplicationConcurrencyException : Exception
{
    public ApplicationConcurrencyException(string objectType, string objectId)
        : base($"The {objectType} '{objectId}' was changed by another user.")
    {
        ObjectType = objectType;
        ObjectId = objectId;
    }

    public string ObjectType { get; }
    public string ObjectId { get; }
}

public sealed class InvalidCommandException : Exception
{
    public InvalidCommandException(string message) : base(message)
    {
    }
}

public interface ILocalTaskAggregateStore
{
    Task<LocalTask?> GetAsync(Guid id, bool includeDeleted = false, CancellationToken cancellationToken = default);
    Task<byte[]> AddAsync(LocalTask task, CancellationToken cancellationToken = default);
    Task<byte[]> UpdateAsync(LocalTask task, byte[] expectedRowVersion, CancellationToken cancellationToken = default);
    Task<byte[]> SoftDeleteAsync(Guid id, byte[] expectedRowVersion, DateTimeOffset deletedAt, CancellationToken cancellationToken = default);
    Task<byte[]> RestoreAsync(Guid id, byte[] expectedRowVersion, DateTimeOffset restoredAt, CancellationToken cancellationToken = default);
}

public interface IStoryExtensionStore
{
    Task<StoryExtensionState?> GetAsync(StoryExtensionKey key, CancellationToken cancellationToken = default);
    Task<byte[]> AddAsync(StoryExtensionState extension, CancellationToken cancellationToken = default);
    Task<byte[]> UpdateAsync(StoryExtensionState extension, byte[] expectedRowVersion, CancellationToken cancellationToken = default);
}

public interface IUserDirectory
{
    Task<(string DisplayName, bool IsActive)?> FindAsync(string immutableId, CancellationToken cancellationToken = default);
}

public interface IProjectDirectory
{
    Task<bool> ExistsAndIsActiveAsync(Guid projectId, CancellationToken cancellationToken = default);
}

public sealed class InMemoryLocalTaskAggregateStore : ILocalTaskAggregateStore
{
    private sealed record Entry(LocalTask Task, byte[] RowVersion, bool Deleted);

    private readonly object _gate = new();
    private readonly Dictionary<Guid, Entry> _entries = [];
    private long _version;

    public Task<LocalTask?> GetAsync(Guid id, bool includeDeleted = false, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (!_entries.TryGetValue(id, out var entry) || !includeDeleted && entry.Deleted)
            {
                return Task.FromResult<LocalTask?>(null);
            }

            return Task.FromResult<LocalTask?>(Clone(entry.Task));
        }
    }

    public Task<byte[]> AddAsync(LocalTask task, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(task);
        lock (_gate)
        {
            if (_entries.ContainsKey(task.Id))
            {
                throw new InvalidOperationException($"Local task '{task.Id}' already exists.");
            }

            var version = NextVersion();
            _entries.Add(task.Id, new Entry(Clone(task), version, false));
            return Task.FromResult(version);
        }
    }

    public Task<byte[]> UpdateAsync(LocalTask task, byte[] expectedRowVersion, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(task);
        lock (_gate)
        {
            var current = GetEntry(task.Id);
            EnsureVersion(current, expectedRowVersion, task.Id);
            var version = NextVersion();
            _entries[task.Id] = current with { Task = Clone(task), RowVersion = version, Deleted = task.IsDeleted };
            return Task.FromResult(version);
        }
    }

    public Task<byte[]> SoftDeleteAsync(Guid id, byte[] expectedRowVersion, DateTimeOffset deletedAt, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            var current = GetEntry(id);
            EnsureVersion(current, expectedRowVersion, id);
            current.Task.SoftDelete(deletedAt);
            var version = NextVersion();
            _entries[id] = current with { RowVersion = version, Deleted = true };
            return Task.FromResult(version);
        }
    }

    public Task<byte[]> RestoreAsync(Guid id, byte[] expectedRowVersion, DateTimeOffset restoredAt, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            var current = GetEntry(id);
            EnsureVersion(current, expectedRowVersion, id);
            current.Task.Restore(restoredAt);
            var version = NextVersion();
            _entries[id] = current with { RowVersion = version, Deleted = false };
            return Task.FromResult(version);
        }
    }

    private Entry GetEntry(Guid id) =>
        _entries.TryGetValue(id, out var entry)
            ? entry
            : throw new KeyNotFoundException($"Local task '{id}' was not found.");

    private static void EnsureVersion(Entry entry, byte[] expected, Guid id)
    {
        if (!entry.RowVersion.AsSpan().SequenceEqual(expected))
        {
            throw new ApplicationConcurrencyException("LocalTask", id.ToString());
        }
    }

    private byte[] NextVersion() => BitConverter.GetBytes(++_version);

    private static LocalTask Clone(LocalTask task) => LocalTask.Rehydrate(
        task.Id,
        task.Title,
        task.TestOwnerId,
        task.ProjectId,
        task.Status,
        task.PercentComplete,
        task.PreviousNonCompletedPercent,
        task.PlannedStart,
        task.PlannedEnd,
        task.Priority,
        task.LinkedStoryKey,
        task.Tags,
        task.CurrentBlockReason,
        task.Notes,
        task.CompletedAt,
        task.CancelledAt,
        task.LastHumanUpdatedAt,
        task.IsDeleted);
}

public sealed class InMemoryUserDirectory : IUserDirectory
{
    private readonly Dictionary<string, (string DisplayName, bool IsActive)> _users;

    public InMemoryUserDirectory(IEnumerable<(string Id, string DisplayName, bool IsActive)>? users = null)
    {
        _users = users?.ToDictionary(value => value.Id, value => (value.DisplayName, value.IsActive), StringComparer.OrdinalIgnoreCase) ?? [];
    }

    public Task<(string DisplayName, bool IsActive)?> FindAsync(string immutableId, CancellationToken cancellationToken = default)
    {
        return Task.FromResult(_users.TryGetValue(immutableId, out var user) ? ((string DisplayName, bool IsActive)?)user : null);
    }
}

public sealed class InMemoryProjectDirectory : IProjectDirectory
{
    private readonly HashSet<Guid> _projects;

    public InMemoryProjectDirectory(IEnumerable<Guid>? projectIds = null)
    {
        _projects = projectIds?.ToHashSet() ?? [];
    }

    public Task<bool> ExistsAndIsActiveAsync(Guid projectId, CancellationToken cancellationToken = default) =>
        Task.FromResult(_projects.Contains(projectId));
}
