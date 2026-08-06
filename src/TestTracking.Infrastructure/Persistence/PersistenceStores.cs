using Microsoft.EntityFrameworkCore;

namespace TestTracking.Infrastructure.Persistence;

public sealed class PersistenceConcurrencyException : Exception
{
    public PersistenceConcurrencyException(string objectType, string objectId, Exception innerException)
        : base($"The {objectType} '{objectId}' was changed by another user. Reload it and retry.", innerException)
    {
    }
}

public sealed class LocalTaskStore
{
    private readonly TrackingDbContext _context;

    public LocalTaskStore(TrackingDbContext context)
    {
        _context = context;
    }

    public Task<List<LocalTaskEntity>> ListAsync(CancellationToken cancellationToken = default) =>
        _context.LocalTasks
            .Include(task => task.Tags)
            .AsNoTracking()
            .ToListAsync(cancellationToken);

    public Task<List<LocalTaskEntity>> ListRecycleBinAsync(CancellationToken cancellationToken = default) =>
        _context.LocalTasks
            .IgnoreQueryFilters()
            .Where(task => task.IsDeleted)
            .Include(task => task.Tags)
            .AsNoTracking()
            .ToListAsync(cancellationToken);

    public async Task AddAsync(LocalTaskEntity task, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(task);
        _context.LocalTasks.Add(task);
        await _context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task UpdateAsync(
        LocalTaskEntity task,
        byte[] expectedRowVersion,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(task);
        ValidateRowVersion(expectedRowVersion);
        var requestedTags = task.Tags.Select(tag => tag.Name).ToArray();

        var current = await _context.LocalTasks
            .Include(value => value.Tags)
            .SingleOrDefaultAsync(value => value.Id == task.Id, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new KeyNotFoundException($"Local task '{task.Id}' was not found.");

        _context.Entry(current).Property(value => value.RowVersion).OriginalValue = expectedRowVersion;
        _context.Entry(current).CurrentValues.SetValues(task);
        _context.Entry(current).Property(value => value.LastHumanUpdatedAt).IsModified = true;
        var normalizedTags = requestedTags
            .Select(tag => LocalTaskTagEntity.Create(task.Id, tag))
            .ToDictionary(tag => tag.NormalizedName, StringComparer.Ordinal);
        foreach (var existingTag in current.Tags.ToArray())
        {
            if (!normalizedTags.ContainsKey(existingTag.NormalizedName))
            {
                current.Tags.Remove(existingTag);
            }
        }
        foreach (var requestedTag in normalizedTags.Values)
        {
            if (current.Tags.All(tag => tag.NormalizedName != requestedTag.NormalizedName))
            {
                current.Tags.Add(requestedTag);
            }
        }

        await SaveWithConcurrencyTranslation(task.Id.ToString(), cancellationToken).ConfigureAwait(false);
    }

    public async Task SoftDeleteAsync(
        Guid id,
        byte[] expectedRowVersion,
        DateTimeOffset deletedAt,
        CancellationToken cancellationToken = default)
    {
        ValidateRowVersion(expectedRowVersion);
        var task = await _context.LocalTasks
            .SingleOrDefaultAsync(value => value.Id == id, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new KeyNotFoundException($"Local task '{id}' was not found.");

        _context.Entry(task).Property(value => value.RowVersion).OriginalValue = expectedRowVersion;
        task.IsDeleted = true;
        task.DeletedAt = deletedAt;
        task.LastHumanUpdatedAt = deletedAt;
        await SaveWithConcurrencyTranslation(id.ToString(), cancellationToken).ConfigureAwait(false);
    }

    public async Task RestoreAsync(
        Guid id,
        byte[] expectedRowVersion,
        DateTimeOffset restoredAt,
        CancellationToken cancellationToken = default)
    {
        ValidateRowVersion(expectedRowVersion);
        var task = await _context.LocalTasks
            .IgnoreQueryFilters()
            .SingleOrDefaultAsync(value => value.Id == id && value.IsDeleted, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new KeyNotFoundException($"Deleted local task '{id}' was not found.");

        _context.Entry(task).Property(value => value.RowVersion).OriginalValue = expectedRowVersion;
        task.IsDeleted = false;
        task.DeletedAt = null;
        task.LastHumanUpdatedAt = restoredAt;
        await SaveWithConcurrencyTranslation(id.ToString(), cancellationToken).ConfigureAwait(false);
    }

    private async Task SaveWithConcurrencyTranslation(string objectId, CancellationToken cancellationToken)
    {
        try
        {
            await _context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException exception)
        {
            throw new PersistenceConcurrencyException(nameof(LocalTaskEntity), objectId, exception);
        }
    }

    private static void ValidateRowVersion(byte[] rowVersion)
    {
        ArgumentNullException.ThrowIfNull(rowVersion);
        if (rowVersion.Length == 0)
        {
            throw new ArgumentException("A row version is required for this operation.", nameof(rowVersion));
        }
    }
}

public sealed class StoryExtensionStore
{
    private readonly TrackingDbContext _context;

    public StoryExtensionStore(TrackingDbContext context)
    {
        _context = context;
    }

    public Task<List<StoryExtensionEntity>> ListAsync(CancellationToken cancellationToken = default) =>
        _context.StoryExtensions
            .Include(story => story.Tags)
            .AsNoTracking()
            .ToListAsync(cancellationToken);

    public async Task AddAsync(StoryExtensionEntity story, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(story);
        _context.StoryExtensions.Add(story);
        await _context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task UpdateAsync(
        StoryExtensionEntity story,
        byte[] expectedRowVersion,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(story);
        ArgumentNullException.ThrowIfNull(expectedRowVersion);
        if (expectedRowVersion.Length == 0)
        {
            throw new ArgumentException("A row version is required for this operation.", nameof(expectedRowVersion));
        }
        var requestedTags = story.Tags.Select(tag => tag.Name).ToArray();

        var current = await _context.StoryExtensions
            .Include(value => value.Tags)
            .SingleOrDefaultAsync(
                value => value.CollectionId == story.CollectionId &&
                         value.ProjectId == story.ProjectId &&
                         value.WorkItemId == story.WorkItemId,
                cancellationToken)
            .ConfigureAwait(false)
            ?? throw new KeyNotFoundException($"Story extension '{FormatKey(story)}' was not found.");

        _context.Entry(current).Property(value => value.RowVersion).OriginalValue = expectedRowVersion;
        _context.Entry(current).CurrentValues.SetValues(story);
        _context.Entry(current).Property(value => value.LastHumanUpdatedAt).IsModified = true;
        var normalizedTags = requestedTags
            .Select(tag => StoryExtensionTagEntity.Create(
                story.CollectionId,
                story.ProjectId,
                story.WorkItemId,
                tag))
            .ToDictionary(tag => tag.NormalizedName, StringComparer.Ordinal);
        foreach (var existingTag in current.Tags.ToArray())
        {
            if (!normalizedTags.ContainsKey(existingTag.NormalizedName))
            {
                current.Tags.Remove(existingTag);
            }
        }
        foreach (var requestedTag in normalizedTags.Values)
        {
            if (current.Tags.All(tag => tag.NormalizedName != requestedTag.NormalizedName))
            {
                current.Tags.Add(requestedTag);
            }
        }

        try
        {
            await _context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException exception)
        {
            throw new PersistenceConcurrencyException(
                nameof(StoryExtensionEntity),
                FormatKey(story),
                exception);
        }
    }

    private static string FormatKey(StoryExtensionEntity story) =>
        $"{story.CollectionId}:{story.ProjectId}:{story.WorkItemId}";
}
