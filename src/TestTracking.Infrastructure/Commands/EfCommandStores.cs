using Microsoft.EntityFrameworkCore;
using TestTracking.Application.Commands;
using TestTracking.Domain;
using TestTracking.Infrastructure.Persistence;

namespace TestTracking.Infrastructure.Commands;

/// <summary>EF adapter for the application aggregate port. Domain rules run before this adapter is called.</summary>
public sealed class EfLocalTaskAggregateStore : ILocalTaskAggregateStore
{
    private readonly TrackingDbContext _context;
    private readonly LocalTaskStore _store;

    public EfLocalTaskAggregateStore(TrackingDbContext context)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _store = new LocalTaskStore(context);
    }

    public async Task<LocalTask?> GetAsync(Guid id, bool includeDeleted = false, CancellationToken cancellationToken = default)
    {
        var query = _context.LocalTasks.AsNoTracking().Include(value => value.Tags);
        var entity = await (includeDeleted ? query.IgnoreQueryFilters() : query)
            .SingleOrDefaultAsync(value => value.Id == id, cancellationToken)
            .ConfigureAwait(false);
        return entity is null ? null : ToDomain(entity);
    }

    public async Task<byte[]> AddAsync(LocalTask task, CancellationToken cancellationToken = default)
    {
        var entity = ToEntity(task);
        await _store.AddAsync(entity, cancellationToken).ConfigureAwait(false);
        return entity.RowVersion.ToArray();
    }

    public async Task<byte[]> UpdateAsync(LocalTask task, byte[] expectedRowVersion, CancellationToken cancellationToken = default)
    {
        try
        {
            return await _store.UpdateAsync(ToEntity(task), expectedRowVersion, cancellationToken).ConfigureAwait(false);
        }
        catch (PersistenceConcurrencyException)
        {
            throw new ApplicationConcurrencyException(nameof(LocalTask), task.Id.ToString());
        }
    }

    public async Task<byte[]> SoftDeleteAsync(Guid id, byte[] expectedRowVersion, DateTimeOffset deletedAt, CancellationToken cancellationToken = default)
    {
        try
        {
            return await _store.SoftDeleteAsync(id, expectedRowVersion, deletedAt, cancellationToken).ConfigureAwait(false);
        }
        catch (PersistenceConcurrencyException)
        {
            throw new ApplicationConcurrencyException(nameof(LocalTask), id.ToString());
        }
    }

    public async Task<byte[]> RestoreAsync(Guid id, byte[] expectedRowVersion, DateTimeOffset restoredAt, CancellationToken cancellationToken = default)
    {
        try
        {
            return await _store.RestoreAsync(id, expectedRowVersion, restoredAt, cancellationToken).ConfigureAwait(false);
        }
        catch (PersistenceConcurrencyException)
        {
            throw new ApplicationConcurrencyException(nameof(LocalTask), id.ToString());
        }
    }

    private static LocalTaskEntity ToEntity(LocalTask task)
    {
        var entity = new LocalTaskEntity
        {
            Id = task.Id,
            Title = task.Title,
            TestOwnerId = task.TestOwnerId,
            Status = task.Status,
            PercentComplete = task.PercentComplete,
            PreviousNonCompletedPercent = task.PreviousNonCompletedPercent,
            PlannedStart = task.PlannedStart,
            PlannedEnd = task.PlannedEnd,
            Priority = task.Priority,
            ProjectId = task.ProjectId,
            LinkedStoryCollectionId = task.LinkedStoryKey?.CollectionId,
            LinkedStoryProjectId = task.LinkedStoryKey?.ProjectId,
            LinkedStoryWorkItemId = task.LinkedStoryKey?.WorkItemId,
            CurrentBlockReason = task.CurrentBlockReason,
            Notes = task.Notes,
            CompletedAt = task.CompletedAt,
            CancelledAt = task.CancelledAt,
            LastHumanUpdatedAt = task.LastHumanUpdatedAt,
            IsDeleted = task.IsDeleted,
        };
        foreach (var tag in task.Tags) entity.Tags.Add(LocalTaskTagEntity.Create(task.Id, tag));
        return entity;
    }

    private static LocalTask ToDomain(LocalTaskEntity entity)
    {
        TfsStableKey? linkedStory = entity.LinkedStoryCollectionId is { } collection &&
                                     entity.LinkedStoryProjectId is { } project &&
                                     entity.LinkedStoryWorkItemId is { } workItem
            ? TfsStableKey.Create(collection, project, workItem)
            : null;
        return LocalTask.Rehydrate(
            entity.Id,
            entity.Title,
            entity.TestOwnerId,
            entity.ProjectId,
            entity.Status,
            entity.PercentComplete,
            entity.PreviousNonCompletedPercent,
            entity.PlannedStart,
            entity.PlannedEnd,
            entity.Priority,
            linkedStory,
            entity.Tags.Select(value => value.Name),
            entity.CurrentBlockReason,
            entity.Notes,
            entity.CompletedAt,
            entity.CancelledAt,
            entity.LastHumanUpdatedAt,
            entity.IsDeleted);
    }
}

public sealed class EfStoryExtensionCommandStore : IStoryExtensionStore
{
    private readonly TrackingDbContext _context;
    private readonly StoryExtensionStore _store;

    public EfStoryExtensionCommandStore(TrackingDbContext context)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _store = new StoryExtensionStore(context);
    }

    public async Task<StoryExtensionState?> GetAsync(StoryExtensionKey key, CancellationToken cancellationToken = default)
    {
        var entity = await _context.StoryExtensions.AsNoTracking().Include(value => value.Tags)
            .SingleOrDefaultAsync(value => value.CollectionId == key.CollectionId && value.ProjectId == key.ProjectId && value.WorkItemId == key.WorkItemId, cancellationToken)
            .ConfigureAwait(false);
        return entity is null
            ? null
            : new StoryExtensionState(key, entity.TestOwnerId, entity.Tags.Select(value => value.Name).ToArray(), entity.Notes, entity.LastHumanUpdatedAt, entity.RowVersion.ToArray());
    }

    public async Task<byte[]> AddAsync(StoryExtensionState extension, CancellationToken cancellationToken = default)
    {
        var entity = new StoryExtensionEntity
        {
            CollectionId = extension.Key.CollectionId,
            ProjectId = extension.Key.ProjectId,
            WorkItemId = extension.Key.WorkItemId,
            TestOwnerId = extension.TestOwnerId,
            Notes = extension.Notes,
            LastHumanUpdatedAt = extension.LastHumanUpdatedAt,
        };
        foreach (var tag in extension.Tags) entity.Tags.Add(StoryExtensionTagEntity.Create(extension.Key.CollectionId, extension.Key.ProjectId, extension.Key.WorkItemId, tag));
        await _store.AddAsync(entity, cancellationToken).ConfigureAwait(false);
        return entity.RowVersion.ToArray();
    }

    public async Task<byte[]> UpdateAsync(StoryExtensionState extension, byte[] expectedRowVersion, CancellationToken cancellationToken = default)
    {
        var entity = new StoryExtensionEntity
        {
            CollectionId = extension.Key.CollectionId,
            ProjectId = extension.Key.ProjectId,
            WorkItemId = extension.Key.WorkItemId,
            TestOwnerId = extension.TestOwnerId,
            Notes = extension.Notes,
            LastHumanUpdatedAt = extension.LastHumanUpdatedAt,
        };
        foreach (var tag in extension.Tags) entity.Tags.Add(StoryExtensionTagEntity.Create(extension.Key.CollectionId, extension.Key.ProjectId, extension.Key.WorkItemId, tag));
        try
        {
            return await _store.UpdateAsync(entity, expectedRowVersion, cancellationToken).ConfigureAwait(false);
        }
        catch (PersistenceConcurrencyException)
        {
            throw new ApplicationConcurrencyException(nameof(StoryExtensionEntity), extension.Key.ToString());
        }
    }
}
