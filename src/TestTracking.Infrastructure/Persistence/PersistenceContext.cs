using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace TestTracking.Infrastructure.Persistence;

public sealed record CurrentActor(string ImmutableId, string DisplayName);

public interface ICurrentActorAccessor
{
    CurrentActor Current { get; }
}

public interface IRequestContextAccessor
{
    string RequestId { get; }
}

public interface ITimeProvider
{
    DateTimeOffset UtcNow { get; }
}

public sealed class TrackingDbContext : DbContext
{
    private readonly ICurrentActorAccessor _actorAccessor;
    private readonly IRequestContextAccessor _requestContextAccessor;
    private readonly ITimeProvider _timeProvider;

    public TrackingDbContext(
        DbContextOptions<TrackingDbContext> options,
        ICurrentActorAccessor actorAccessor,
        IRequestContextAccessor requestContextAccessor,
        ITimeProvider timeProvider)
        : base(options)
    {
        _actorAccessor = actorAccessor;
        _requestContextAccessor = requestContextAccessor;
        _timeProvider = timeProvider;
    }

    public DbSet<TrackedUserEntity> TrackedUsers => Set<TrackedUserEntity>();
    public DbSet<ProjectEntity> Projects => Set<ProjectEntity>();
    public DbSet<LocalTaskEntity> LocalTasks => Set<LocalTaskEntity>();
    public DbSet<StoryExtensionEntity> StoryExtensions => Set<StoryExtensionEntity>();
    public DbSet<SyncConfigurationEntity> SyncConfigurations => Set<SyncConfigurationEntity>();
    public DbSet<SyncScopeEntity> SyncScopes => Set<SyncScopeEntity>();
    public DbSet<TestPlanSelectionEntity> TestPlanSelections => Set<TestPlanSelectionEntity>();
    public DbSet<StateMappingEntity> StateMappings => Set<StateMappingEntity>();
    public DbSet<IdentityMappingEntity> IdentityMappings => Set<IdentityMappingEntity>();
    public DbSet<AuditEventEntity> AuditEvents => Set<AuditEventEntity>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ConfigureUsers(modelBuilder.Entity<TrackedUserEntity>());
        ConfigureProjects(modelBuilder.Entity<ProjectEntity>());
        ConfigureLocalTasks(modelBuilder.Entity<LocalTaskEntity>());
        ConfigureStoryExtensions(modelBuilder.Entity<StoryExtensionEntity>());
        ConfigureConfiguration(modelBuilder);
        ConfigureAudit(modelBuilder.Entity<AuditEventEntity>());
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        AddAuditEvents();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(
        bool acceptAllChangesOnSuccess,
        CancellationToken cancellationToken = default)
    {
        AddAuditEvents();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    private static void ConfigureUsers(EntityTypeBuilder<TrackedUserEntity> entity)
    {
        entity.ToTable("TrackedUsers");
        entity.HasKey(user => user.ImmutableId);
        entity.Property(user => user.ImmutableId).HasMaxLength(200).ValueGeneratedNever();
        entity.Property(user => user.DisplayName).HasMaxLength(200).IsRequired();
        entity.Property(user => user.Email).HasMaxLength(320).IsRequired();
        entity.HasIndex(user => user.Email);
    }

    private static void ConfigureProjects(EntityTypeBuilder<ProjectEntity> entity)
    {
        entity.ToTable("Projects");
        entity.HasKey(project => project.ProjectId);
        entity.Property(project => project.ProjectId).ValueGeneratedNever();
        entity.Property(project => project.Name).HasMaxLength(200).IsRequired();
        entity.HasIndex(project => project.Name).IsUnique();
    }

    private static void ConfigureLocalTasks(EntityTypeBuilder<LocalTaskEntity> entity)
    {
        entity.ToTable("LocalTasks");
        entity.HasKey(task => task.Id);
        entity.Property(task => task.Id).ValueGeneratedNever();
        entity.Property(task => task.Title).HasMaxLength(200).IsRequired();
        entity.Property(task => task.TestOwnerId).HasMaxLength(200).IsRequired();
        entity.Property(task => task.CurrentBlockReason).HasMaxLength(2000);
        entity.Property(task => task.Notes).HasMaxLength(2000);
        entity.Property(task => task.Status).HasConversion<string>().HasMaxLength(32);
        entity.Property(task => task.RowVersion).IsRowVersion();
        entity.HasQueryFilter(task => !task.IsDeleted);
        entity.HasIndex(task => new { task.ProjectId, task.IsDeleted });
        entity.HasIndex(task => task.TestOwnerId);

        var tag = entity.OwnsMany<LocalTaskTagEntity>(task => task.Tags);
        tag.ToTable("LocalTaskTags");
        tag.WithOwner(value => value.LocalTask).HasForeignKey(value => value.LocalTaskId);
        tag.HasKey(value => new { value.LocalTaskId, value.NormalizedName });
        tag.Property(value => value.Name).HasMaxLength(50).IsRequired();
        tag.Property(value => value.NormalizedName).HasMaxLength(50).IsRequired();
        tag.HasIndex(value => new { value.LocalTaskId, value.NormalizedName }).IsUnique();
    }

    private static void ConfigureStoryExtensions(EntityTypeBuilder<StoryExtensionEntity> entity)
    {
        entity.ToTable("StoryExtensions");
        entity.HasKey(story => new { story.CollectionId, story.ProjectId, story.WorkItemId });
        entity.Property(story => story.TestOwnerId).HasMaxLength(200);
        entity.Property(story => story.Notes).HasMaxLength(2000);
        entity.Property(story => story.RowVersion).IsRowVersion();
        entity.HasIndex(story => story.TestOwnerId);

        var tag = entity.OwnsMany<StoryExtensionTagEntity>(story => story.Tags);
        tag.ToTable("StoryExtensionTags");
        tag.WithOwner(value => value.StoryExtension).HasForeignKey(
            value => new { value.CollectionId, value.ProjectId, value.WorkItemId });
        tag.HasKey(value => new { value.CollectionId, value.ProjectId, value.WorkItemId, value.NormalizedName });
        tag.Property(value => value.Name).HasMaxLength(50).IsRequired();
        tag.Property(value => value.NormalizedName).HasMaxLength(50).IsRequired();
        tag.HasIndex(value => new { value.CollectionId, value.ProjectId, value.WorkItemId, value.NormalizedName }).IsUnique();
    }

    private static void ConfigureConfiguration(ModelBuilder modelBuilder)
    {
        var configuration = modelBuilder.Entity<SyncConfigurationEntity>();
        configuration.ToTable("SyncConfigurations");
        configuration.HasKey(value => value.Id);
        configuration.Property(value => value.Name).HasMaxLength(200).IsRequired();
        configuration.Property(value => value.SecretReference).HasMaxLength(500).IsRequired();
        configuration.HasIndex(value => value.ConfigVersion).IsUnique();

        var scope = modelBuilder.Entity<SyncScopeEntity>();
        scope.ToTable("SyncScopes");
        scope.HasKey(value => value.Id);
        scope.Property(value => value.ScopeNodeId).HasMaxLength(200).IsRequired();
        scope.HasIndex(value => new { value.ConfigurationId, value.ConfigVersion, value.ScopeNodeId }).IsUnique();

        var plan = modelBuilder.Entity<TestPlanSelectionEntity>();
        plan.ToTable("TestPlanSelections");
        plan.HasKey(value => value.Id);
        plan.HasIndex(value => new { value.ConfigurationId, value.ConfigVersion, value.CollectionId, value.ProjectId, value.PlanId }).IsUnique();

        var state = modelBuilder.Entity<StateMappingEntity>();
        state.ToTable("StateMappings");
        state.HasKey(value => value.Id);
        state.Property(value => value.TfsState).HasMaxLength(100).IsRequired();
        state.Property(value => value.WorkStatus).HasConversion<string>().HasMaxLength(32);
        state.HasIndex(value => new { value.ConfigurationId, value.ConfigVersion, value.TfsState }).IsUnique();

        var identity = modelBuilder.Entity<IdentityMappingEntity>();
        identity.ToTable("IdentityMappings");
        identity.HasKey(value => value.Id);
        identity.Property(value => value.TfsIdentityId).HasMaxLength(200).IsRequired();
        identity.Property(value => value.AdImmutableId).HasMaxLength(200).IsRequired();
        identity.HasIndex(value => new { value.ConfigurationId, value.ConfigVersion, value.TfsIdentityId }).IsUnique();
    }

    private static void ConfigureAudit(EntityTypeBuilder<AuditEventEntity> entity)
    {
        entity.ToTable("AuditEvents");
        entity.HasKey(audit => audit.Id);
        entity.Property(audit => audit.ObjectType).HasMaxLength(200).IsRequired();
        entity.Property(audit => audit.ObjectId).HasMaxLength(500).IsRequired();
        entity.Property(audit => audit.Operation).HasMaxLength(50).IsRequired();
        entity.Property(audit => audit.ActorImmutableId).HasMaxLength(200).IsRequired();
        entity.Property(audit => audit.ActorDisplayName).HasMaxLength(200).IsRequired();
        entity.Property(audit => audit.RequestId).HasMaxLength(200).IsRequired();
        entity.HasIndex(audit => new { audit.ObjectType, audit.ObjectId, audit.OccurredAt });
        entity.HasIndex(audit => audit.RequestId);
    }

    private void AddAuditEvents()
    {
        ChangeTracker.DetectChanges();
        var candidates = ChangeTracker.Entries()
            .Where(entry => entry.Entity is not AuditEventEntity)
            .Where(entry => entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
            .ToArray();

        foreach (var entry in candidates)
        {
            AuditEvents.Add(CreateAuditEvent(entry));
        }
    }

    private AuditEventEntity CreateAuditEvent(EntityEntry entry)
    {
        var operation = ResolveOperation(entry);
        return new AuditEventEntity
        {
            ObjectType = entry.Metadata.ClrType.Name,
            ObjectId = string.Join(
                ":",
                entry.Metadata.FindPrimaryKey()!.Properties.Select(property =>
                    entry.Property(property.Name).CurrentValue?.ToString() ?? string.Empty)),
            Operation = operation,
            BeforeJson = entry.State == EntityState.Added ? null : SerializeValues(entry, useOriginalValues: true),
            AfterJson = entry.State == EntityState.Deleted ? null : SerializeValues(entry, useOriginalValues: false),
            ActorImmutableId = _actorAccessor.Current.ImmutableId,
            ActorDisplayName = _actorAccessor.Current.DisplayName,
            OccurredAt = _timeProvider.UtcNow,
            RequestId = _requestContextAccessor.RequestId,
        };
    }

    private static string ResolveOperation(EntityEntry entry)
    {
        if (IsConfiguration(entry.Entity))
        {
            return "ConfigurationChange";
        }

        if (entry.Entity is LocalTaskEntity && entry.State == EntityState.Modified)
        {
            var deleted = entry.Property(nameof(LocalTaskEntity.IsDeleted));
            if (deleted.IsModified && deleted.OriginalValue is bool before && deleted.CurrentValue is bool after)
            {
                return (before, after) switch
                {
                    (false, true) => "SoftDelete",
                    (true, false) => "Restore",
                    _ => "Update",
                };
            }
        }

        return entry.State switch
        {
            EntityState.Added => "Create",
            EntityState.Modified => "Update",
            EntityState.Deleted => "Delete",
            _ => throw new InvalidOperationException($"Unsupported audit state {entry.State}."),
        };
    }

    private static bool IsConfiguration(object entity) =>
        entity is SyncConfigurationEntity or SyncScopeEntity or TestPlanSelectionEntity or StateMappingEntity or IdentityMappingEntity;

    private static string SerializeValues(EntityEntry entry, bool useOriginalValues)
    {
        var values = entry.Properties
            .Where(property => !IsAuditNoise(property.Metadata.Name))
            .OrderBy(property => property.Metadata.Name, StringComparer.Ordinal)
            .ToDictionary(
                property => property.Metadata.Name,
                property => useOriginalValues ? property.OriginalValue : property.CurrentValue,
                StringComparer.Ordinal);

        return JsonSerializer.Serialize(values);
    }

    private static bool IsAuditNoise(string propertyName) =>
        propertyName.Equals("RowVersion", StringComparison.OrdinalIgnoreCase) ||
        propertyName.Contains("Secret", StringComparison.OrdinalIgnoreCase) ||
        propertyName.Contains("Password", StringComparison.OrdinalIgnoreCase) ||
        propertyName.Contains("Credential", StringComparison.OrdinalIgnoreCase) ||
        propertyName.Contains("AccessToken", StringComparison.OrdinalIgnoreCase) ||
        propertyName.Contains("RefreshToken", StringComparison.OrdinalIgnoreCase);
}
