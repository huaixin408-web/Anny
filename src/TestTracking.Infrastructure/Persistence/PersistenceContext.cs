using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace TestTracking.Infrastructure.Persistence;

public sealed record CurrentActor(string ImmutableId, string DisplayName, bool IsFallback = false);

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
    public DbSet<SyncRunEntity> SyncRuns => Set<SyncRunEntity>();
    public DbSet<PublishedSnapshotEntity> PublishedSnapshots => Set<PublishedSnapshotEntity>();
    public DbSet<StagingStoryEntity> StagingStories => Set<StagingStoryEntity>();
    public DbSet<PublishedStoryEntity> PublishedStories => Set<PublishedStoryEntity>();
    public DbSet<StagingTestCaseEntity> StagingTestCases => Set<StagingTestCaseEntity>();
    public DbSet<PublishedTestCaseEntity> PublishedTestCases => Set<PublishedTestCaseEntity>();
    public DbSet<StagingStoryTestCaseLinkEntity> StagingStoryTestCaseLinks => Set<StagingStoryTestCaseLinkEntity>();
    public DbSet<PublishedStoryTestCaseLinkEntity> PublishedStoryTestCaseLinks => Set<PublishedStoryTestCaseLinkEntity>();
    public DbSet<StagingTestResultEntity> StagingTestResults => Set<StagingTestResultEntity>();
    public DbSet<PublishedTestResultEntity> PublishedTestResults => Set<PublishedTestResultEntity>();
    internal DbSet<AuditEventEntity> AuditEvents => Set<AuditEventEntity>();

    public IQueryable<AuditEventEntity> QueryAuditEvents() =>
        Set<AuditEventEntity>().AsNoTracking();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ConfigureUsers(modelBuilder.Entity<TrackedUserEntity>());
        ConfigureProjects(modelBuilder.Entity<ProjectEntity>());
        ConfigureLocalTasks(modelBuilder.Entity<LocalTaskEntity>());
        ConfigureStoryExtensions(modelBuilder.Entity<StoryExtensionEntity>());
        ConfigureConfiguration(modelBuilder);
        ConfigureSnapshots(modelBuilder);
        ConfigureAudit(modelBuilder.Entity<AuditEventEntity>());
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        var auditEvents = new List<AuditEventEntity>();
        try
        {
            EnsureAuditEventsAreAppendOnly();
            ConvertLocalTaskDeletesToSoftDeletes();
            TouchOwnersForDirectTagChanges();
            auditEvents.AddRange(AddAuditEvents());
            return base.SaveChanges(acceptAllChangesOnSuccess);
        }
        catch
        {
            DetachAuditEvents(auditEvents);
            throw;
        }
    }

    public override Task<int> SaveChangesAsync(
        bool acceptAllChangesOnSuccess,
        CancellationToken cancellationToken = default)
    {
        return SaveChangesAsyncCore(acceptAllChangesOnSuccess, cancellationToken);
    }

    private async Task<int> SaveChangesAsyncCore(
        bool acceptAllChangesOnSuccess,
        CancellationToken cancellationToken)
    {
        var auditEvents = new List<AuditEventEntity>();
        try
        {
            EnsureAuditEventsAreAppendOnly();
            ConvertLocalTaskDeletesToSoftDeletes();
            TouchOwnersForDirectTagChanges();
            auditEvents.AddRange(AddAuditEvents());
            return await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken)
                .ConfigureAwait(false);
        }
        catch
        {
            DetachAuditEvents(auditEvents);
            throw;
        }
    }

    private static void ConfigureUsers(EntityTypeBuilder<TrackedUserEntity> entity)
    {
        entity.ToTable("TrackedUsers");
        entity.HasKey(user => user.ImmutableId);
        entity.Property(user => user.ImmutableId).HasMaxLength(200).ValueGeneratedNever();
        entity.Property(user => user.DisplayName).HasMaxLength(200).IsRequired();
        entity.Property(user => user.Email).HasMaxLength(320).IsRequired();
        entity.HasIndex(user => user.Email).HasDatabaseName("IX_TrackedUsers_Email");
    }

    private static void ConfigureProjects(EntityTypeBuilder<ProjectEntity> entity)
    {
        entity.ToTable("Projects");
        entity.HasKey(project => project.ProjectId);
        entity.Property(project => project.ProjectId).ValueGeneratedNever();
        entity.Property(project => project.Name).HasMaxLength(200).IsRequired();
        entity.HasIndex(project => project.Name).IsUnique().HasDatabaseName("IX_Projects_Name");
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
        entity.HasIndex(task => new { task.ProjectId, task.IsDeleted })
            .HasDatabaseName("IX_LocalTasks_ProjectId_IsDeleted");
        entity.HasIndex(task => task.TestOwnerId).HasDatabaseName("IX_LocalTasks_TestOwnerId");

        var tag = entity.OwnsMany<LocalTaskTagEntity>(task => task.Tags);
        tag.ToTable("LocalTaskTags");
        tag.WithOwner(value => value.LocalTask)
            .HasForeignKey(value => value.LocalTaskId)
            .HasConstraintName("FK_LocalTaskTags_LocalTasks_LocalTaskId");
        tag.HasKey(value => new { value.LocalTaskId, value.NormalizedName });
        tag.Property(value => value.Name).HasMaxLength(50).IsRequired();
        tag.Property(value => value.NormalizedName).HasMaxLength(50).IsRequired();
    }

    private static void ConfigureStoryExtensions(EntityTypeBuilder<StoryExtensionEntity> entity)
    {
        entity.ToTable("StoryExtensions");
        entity.HasKey(story => new { story.CollectionId, story.ProjectId, story.WorkItemId });
        entity.Property(story => story.TestOwnerId).HasMaxLength(200);
        entity.Property(story => story.Notes).HasMaxLength(2000);
        entity.Property(story => story.RowVersion).IsRowVersion();
        entity.HasIndex(story => story.TestOwnerId).HasDatabaseName("IX_StoryExtensions_TestOwnerId");

        var tag = entity.OwnsMany<StoryExtensionTagEntity>(story => story.Tags);
        tag.ToTable("StoryExtensionTags");
        tag.WithOwner(value => value.StoryExtension)
            .HasForeignKey(value => new { value.CollectionId, value.ProjectId, value.WorkItemId })
            .HasConstraintName("FK_StoryExtensionTags_StoryExtensions");
        tag.HasKey(value => new { value.CollectionId, value.ProjectId, value.WorkItemId, value.NormalizedName });
        tag.Property(value => value.Name).HasMaxLength(50).IsRequired();
        tag.Property(value => value.NormalizedName).HasMaxLength(50).IsRequired();
    }

    private static void ConfigureConfiguration(ModelBuilder modelBuilder)
    {
        var configuration = modelBuilder.Entity<SyncConfigurationEntity>();
        configuration.ToTable("SyncConfigurations");
        configuration.HasKey(value => value.Id);
        configuration.Property(value => value.Name).HasMaxLength(200).IsRequired();
        configuration.Property(value => value.SecretReference).HasMaxLength(500).IsRequired();
        configuration.HasAlternateKey(value => new { value.Id, value.ConfigVersion })
            .HasName("AK_SyncConfigurations_Id_ConfigVersion");
        configuration.HasIndex(value => value.ConfigVersion)
            .HasDatabaseName("IX_SyncConfigurations_ConfigVersion");

        var scope = modelBuilder.Entity<SyncScopeEntity>();
        scope.ToTable("SyncScopes");
        scope.HasKey(value => value.Id);
        scope.Property(value => value.ScopeNodeId).HasMaxLength(200).IsRequired();
        scope.HasIndex(value => new { value.ConfigurationId, value.ConfigVersion, value.ScopeNodeId })
            .IsUnique()
            .HasDatabaseName("IX_SyncScopes_Config_Node");
        scope.HasOne<SyncConfigurationEntity>()
            .WithMany()
            .HasForeignKey(value => new { value.ConfigurationId, value.ConfigVersion })
            .HasPrincipalKey(value => new { value.Id, value.ConfigVersion })
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("FK_SyncScopes_SyncConfigurations");

        var plan = modelBuilder.Entity<TestPlanSelectionEntity>();
        plan.ToTable("TestPlanSelections");
        plan.HasKey(value => value.Id);
        plan.HasIndex(value => new { value.ConfigurationId, value.ConfigVersion, value.CollectionId, value.ProjectId, value.PlanId })
            .IsUnique()
            .HasDatabaseName("IX_TestPlanSelections_Config_Plan");
        plan.HasOne<SyncConfigurationEntity>()
            .WithMany()
            .HasForeignKey(value => new { value.ConfigurationId, value.ConfigVersion })
            .HasPrincipalKey(value => new { value.Id, value.ConfigVersion })
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("FK_TestPlanSelections_SyncConfigurations");

        var state = modelBuilder.Entity<StateMappingEntity>();
        state.ToTable("StateMappings");
        state.HasKey(value => value.Id);
        state.Property(value => value.TfsState).HasMaxLength(100).IsRequired();
        state.Property(value => value.WorkStatus).HasConversion<string>().HasMaxLength(32);
        state.HasIndex(value => new { value.ConfigurationId, value.ConfigVersion, value.TfsState })
            .IsUnique()
            .HasDatabaseName("IX_StateMappings_Config_State");
        state.HasOne<SyncConfigurationEntity>()
            .WithMany()
            .HasForeignKey(value => new { value.ConfigurationId, value.ConfigVersion })
            .HasPrincipalKey(value => new { value.Id, value.ConfigVersion })
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("FK_StateMappings_SyncConfigurations");

        var identity = modelBuilder.Entity<IdentityMappingEntity>();
        identity.ToTable("IdentityMappings");
        identity.HasKey(value => value.Id);
        identity.Property(value => value.TfsIdentityId).HasMaxLength(200).IsRequired();
        identity.Property(value => value.AdImmutableId).HasMaxLength(200).IsRequired();
        identity.HasIndex(value => new { value.ConfigurationId, value.ConfigVersion, value.TfsIdentityId })
            .IsUnique()
            .HasDatabaseName("IX_IdentityMappings_Config_Identity");
        identity.HasOne<SyncConfigurationEntity>()
            .WithMany()
            .HasForeignKey(value => new { value.ConfigurationId, value.ConfigVersion })
            .HasPrincipalKey(value => new { value.Id, value.ConfigVersion })
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("FK_IdentityMappings_SyncConfigurations");
    }

    private static void ConfigureAudit(EntityTypeBuilder<AuditEventEntity> entity)
    {
        entity.ToTable("AuditEvents");
        entity.HasKey(audit => audit.Id);
        entity.Property(audit => audit.Id).UseIdentityColumn();
        entity.Property(audit => audit.ObjectType).HasMaxLength(200).IsRequired();
        entity.Property(audit => audit.ObjectId).HasMaxLength(500).IsRequired();
        entity.Property(audit => audit.Operation).HasMaxLength(50).IsRequired();
        entity.Property(audit => audit.ActorImmutableId).HasMaxLength(200).IsRequired();
        entity.Property(audit => audit.ActorDisplayName).HasMaxLength(200).IsRequired();
        entity.Property(audit => audit.RequestId).HasMaxLength(200).IsRequired();
        entity.HasIndex(audit => new { audit.ObjectType, audit.ObjectId, audit.OccurredAt })
            .HasDatabaseName("IX_AuditEvents_Object");
        entity.HasIndex(audit => audit.RequestId).HasDatabaseName("IX_AuditEvents_RequestId");
    }

    private static void ConfigureSnapshots(ModelBuilder modelBuilder)
    {
        var run = modelBuilder.Entity<SyncRunEntity>();
        run.ToTable("SyncRuns");
        run.HasKey(value => value.RunId);
        run.Property(value => value.RunId).ValueGeneratedNever();
        run.Property(value => value.ConfigVersion).IsRequired();
        run.Property(value => value.Status).HasConversion<string>().HasMaxLength(32);
        run.Property(value => value.SanitizedError).HasMaxLength(500);
        run.Property(value => value.Counts).HasMaxLength(4000).IsRequired();
        run.Property(value => value.StageCompleted).IsRequired();
        run.Property(value => value.StagedSnapshotId);
        run.Property(value => value.ConfiguredPlanIdsJson).HasMaxLength(2000).IsRequired();
        run.HasIndex(value => new { value.ConfigVersion, value.AttemptedAt })
            .HasDatabaseName("IX_SyncRuns_Config_AttemptedAt");
        run.HasIndex(value => value.Status).HasDatabaseName("IX_SyncRuns_Status");

        var snapshot = modelBuilder.Entity<PublishedSnapshotEntity>();
        snapshot.ToTable("PublishedSnapshots");
        snapshot.HasKey(value => value.SnapshotId);
        snapshot.Property(value => value.SnapshotId).ValueGeneratedNever();
        snapshot.Property(value => value.ConfiguredPlanIdsJson).HasMaxLength(2000).IsRequired();
        snapshot.HasIndex(value => new { value.ConfigVersion, value.PublishedAt })
            .HasDatabaseName("IX_PublishedSnapshots_Config_PublishedAt");
        snapshot.HasIndex(value => new { value.IsCurrent, value.PublishedAt })
            .HasDatabaseName("IX_PublishedSnapshots_Current_PublishedAt");
        snapshot.HasOne<SyncRunEntity>()
            .WithMany()
            .HasForeignKey(value => value.RunId)
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("FK_PublishedSnapshots_SyncRuns");

        ConfigureSnapshotStory<StagingStoryEntity>(modelBuilder, "StagingStories");
        ConfigureSnapshotStory<PublishedStoryEntity>(modelBuilder, "PublishedStories");
        ConfigureSnapshotCase<StagingTestCaseEntity>(modelBuilder, "StagingTestCases");
        ConfigureSnapshotCase<PublishedTestCaseEntity>(modelBuilder, "PublishedTestCases");
        ConfigureSnapshotLink<StagingStoryTestCaseLinkEntity>(modelBuilder, "StagingStoryTestCaseLinks");
        ConfigureSnapshotLink<PublishedStoryTestCaseLinkEntity>(modelBuilder, "PublishedStoryTestCaseLinks");
        ConfigureSnapshotResult<StagingTestResultEntity>(modelBuilder, "StagingTestResults");
        ConfigureSnapshotResult<PublishedTestResultEntity>(modelBuilder, "PublishedTestResults");
    }

    private static void ConfigureSnapshotStory<T>(ModelBuilder modelBuilder, string table)
        where T : SnapshotStoryEntityBase
    {
        var entity = modelBuilder.Entity<T>();
        entity.ToTable(table);
        if (typeof(T) == typeof(StagingStoryEntity))
        {
            entity.HasKey(value => new { value.RunId, value.SnapshotId, value.CollectionId, value.ProjectId, value.WorkItemId });
            entity.HasOne<SyncRunEntity>().WithMany().HasForeignKey(value => value.RunId)
                .OnDelete(DeleteBehavior.Cascade).HasConstraintName("FK_StagingStories_SyncRuns");
        }
        else
        {
            entity.HasKey(value => new { value.SnapshotId, value.CollectionId, value.ProjectId, value.WorkItemId });
        }
        entity.Property(value => value.Title).HasMaxLength(200);
        entity.Property(value => value.State).HasMaxLength(100);
        entity.Property(value => value.AreaPath).HasMaxLength(500);
        entity.Property(value => value.IterationPath).HasMaxLength(500);
        entity.Property(value => value.FieldsJson).HasMaxLength(4000).IsRequired();
        entity.Property(value => value.ScopeIdsJson).HasMaxLength(4000).IsRequired();
        entity.Property(value => value.RelationsJson).HasMaxLength(8000).IsRequired();
        if (typeof(T) == typeof(StagingStoryEntity))
        {
            entity.HasIndex(value => new { value.RunId, value.CollectionId, value.ProjectId, value.WorkItemId })
                .HasDatabaseName($"IX_{table}_StableKey");
        }
        else
        {
            entity.HasIndex(value => new { value.CollectionId, value.ProjectId, value.WorkItemId })
                .HasDatabaseName($"IX_{table}_StableKey");
        }
        if (typeof(T) == typeof(PublishedStoryEntity))
        {
            entity.HasOne<PublishedSnapshotEntity>().WithMany().HasForeignKey(value => value.SnapshotId)
                .OnDelete(DeleteBehavior.Cascade).HasConstraintName("FK_PublishedStories_Snapshots");
        }
    }

    private static void ConfigureSnapshotCase<T>(ModelBuilder modelBuilder, string table)
        where T : SnapshotTestCaseEntityBase
    {
        var entity = modelBuilder.Entity<T>();
        entity.ToTable(table);
        if (typeof(T) == typeof(StagingTestCaseEntity))
        {
            entity.HasKey(value => new { value.RunId, value.SnapshotId, value.CollectionId, value.ProjectId, value.WorkItemId });
            entity.HasOne<SyncRunEntity>().WithMany().HasForeignKey(value => value.RunId)
                .OnDelete(DeleteBehavior.Cascade).HasConstraintName("FK_StagingTestCases_SyncRuns");
        }
        else
        {
            entity.HasKey(value => new { value.SnapshotId, value.CollectionId, value.ProjectId, value.WorkItemId });
        }
        if (typeof(T) == typeof(StagingTestCaseEntity))
        {
            entity.HasIndex(value => new { value.RunId, value.CollectionId, value.ProjectId, value.WorkItemId })
                .HasDatabaseName($"IX_{table}_StableKey");
        }
        else
        {
            entity.HasIndex(value => new { value.CollectionId, value.ProjectId, value.WorkItemId })
                .HasDatabaseName($"IX_{table}_StableKey");
        }
        if (typeof(T) == typeof(PublishedTestCaseEntity))
        {
            entity.HasOne<PublishedSnapshotEntity>().WithMany().HasForeignKey(value => value.SnapshotId)
                .OnDelete(DeleteBehavior.Cascade).HasConstraintName("FK_PublishedTestCases_Snapshots");
        }
    }

    private static void ConfigureSnapshotLink<T>(ModelBuilder modelBuilder, string table)
        where T : SnapshotStoryTestCaseLinkEntityBase
    {
        var entity = modelBuilder.Entity<T>();
        entity.ToTable(table);
        if (typeof(T) == typeof(StagingStoryTestCaseLinkEntity))
        {
            entity.HasKey(value => new
            {
                value.RunId,
                value.SnapshotId,
                value.StoryCollectionId,
                value.StoryProjectId,
                value.StoryWorkItemId,
                value.TestCaseCollectionId,
                value.TestCaseProjectId,
                value.TestCaseWorkItemId,
            });
            entity.HasOne<SyncRunEntity>().WithMany().HasForeignKey(value => value.RunId)
                .OnDelete(DeleteBehavior.Cascade).HasConstraintName("FK_StagingStoryTestCaseLinks_SyncRuns");
        }
        else
        {
            entity.HasKey(value => new
            {
                value.SnapshotId,
                value.StoryCollectionId,
                value.StoryProjectId,
                value.StoryWorkItemId,
                value.TestCaseCollectionId,
                value.TestCaseProjectId,
                value.TestCaseWorkItemId,
            });
        }
        entity.Property(value => value.Relation).HasMaxLength(200);
        if (typeof(T) == typeof(StagingStoryTestCaseLinkEntity))
        {
            entity.HasIndex(value => new { value.RunId, value.SnapshotId, value.TestCaseCollectionId, value.TestCaseProjectId, value.TestCaseWorkItemId })
                .HasDatabaseName($"IX_{table}_TestCase");
        }
        else
        {
            entity.HasIndex(value => new { value.SnapshotId, value.TestCaseCollectionId, value.TestCaseProjectId, value.TestCaseWorkItemId })
                .HasDatabaseName($"IX_{table}_TestCase");
        }
        if (typeof(T) == typeof(PublishedStoryTestCaseLinkEntity))
        {
            entity.HasOne<PublishedSnapshotEntity>().WithMany().HasForeignKey(value => value.SnapshotId)
                .OnDelete(DeleteBehavior.Cascade).HasConstraintName("FK_PublishedStoryTestCaseLinks_Snapshots");
        }
    }

    private static void ConfigureSnapshotResult<T>(ModelBuilder modelBuilder, string table)
        where T : SnapshotTestResultEntityBase
    {
        var entity = modelBuilder.Entity<T>();
        entity.ToTable(table);
        if (typeof(T) == typeof(StagingTestResultEntity))
        {
            entity.HasKey(value => new { value.RunId, value.SnapshotId, value.CollectionId, value.ProjectId, value.TestCaseId, value.PlanId, value.ResultId });
            entity.HasOne<SyncRunEntity>().WithMany().HasForeignKey(value => value.RunId)
                .OnDelete(DeleteBehavior.Cascade).HasConstraintName("FK_StagingTestResults_SyncRuns");
        }
        else
        {
            entity.HasKey(value => new { value.SnapshotId, value.CollectionId, value.ProjectId, value.TestCaseId, value.PlanId, value.ResultId });
        }
        entity.Property(value => value.Outcome).HasMaxLength(32).IsRequired();
        if (typeof(T) == typeof(StagingTestResultEntity))
        {
            entity.HasIndex(value => new { value.RunId, value.SnapshotId, value.CollectionId, value.ProjectId, value.TestCaseId, value.CompletedDate, value.ResultId })
                .HasDatabaseName($"IX_{table}_Latest");
        }
        else
        {
            entity.HasIndex(value => new { value.SnapshotId, value.CollectionId, value.ProjectId, value.TestCaseId, value.CompletedDate, value.ResultId })
                .HasDatabaseName($"IX_{table}_Latest");
        }
        if (typeof(T) == typeof(PublishedTestResultEntity))
        {
            entity.HasOne<PublishedSnapshotEntity>().WithMany().HasForeignKey(value => value.SnapshotId)
                .OnDelete(DeleteBehavior.Cascade).HasConstraintName("FK_PublishedTestResults_Snapshots");
        }
    }

    private void ConvertLocalTaskDeletesToSoftDeletes()
    {
        ChangeTracker.DetectChanges();
        var deletedTasks = ChangeTracker.Entries<LocalTaskEntity>()
            .Where(entry => entry.State == EntityState.Deleted)
            .ToArray();
        if (deletedTasks.Length == 0)
        {
            return;
        }

        var deletedTaskIds = deletedTasks.Select(entry => entry.Entity.Id).ToHashSet();
        var deletedAt = _timeProvider.UtcNow;
        foreach (var entry in deletedTasks)
        {
            entry.State = EntityState.Unchanged;
            entry.Entity.IsDeleted = true;
            entry.Entity.DeletedAt = deletedAt;
            entry.Entity.LastHumanUpdatedAt = deletedAt;
        }

        foreach (var tagEntry in ChangeTracker.Entries<LocalTaskTagEntity>()
                     .Where(entry =>
                         entry.State == EntityState.Deleted &&
                         deletedTaskIds.Contains(entry.Entity.LocalTaskId)))
        {
            tagEntry.State = EntityState.Unchanged;
        }
    }

    private IReadOnlyList<AuditEventEntity> AddAuditEvents()
    {
        ChangeTracker.DetectChanges();
        var candidates = ChangeTracker.Entries()
            .Where(entry => entry.Entity is not AuditEventEntity)
            .Where(entry => !IsSyncSnapshotEntity(entry.Entity))
            .Where(entry => entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
            .ToArray();

        var auditEvents = candidates
            .Select(CreateAuditEvent)
            .ToArray();
        AuditEvents.AddRange(auditEvents);
        return auditEvents;
    }

    private void EnsureAuditEventsAreAppendOnly()
    {
        ChangeTracker.DetectChanges();
        if (ChangeTracker.Entries<AuditEventEntity>()
            .Any(entry => entry.State != EntityState.Unchanged))
        {
            throw new InvalidOperationException(
                "Audit events are append-only and may not be added, modified, or deleted directly.");
        }
    }

    private void DetachAuditEvents(IEnumerable<AuditEventEntity> auditEvents)
    {
        foreach (var auditEvent in auditEvents)
        {
            Entry(auditEvent).State = EntityState.Detached;
        }
    }

    private void TouchOwnersForDirectTagChanges()
    {
        ChangeTracker.DetectChanges();
        var localTaskTagChanges = ChangeTracker.Entries<LocalTaskTagEntity>()
            .Where(entry => entry.State is EntityState.Added or EntityState.Deleted)
            .ToArray();
        var storyTagChanges = ChangeTracker.Entries<StoryExtensionTagEntity>()
            .Where(entry => entry.State is EntityState.Added or EntityState.Deleted)
            .ToArray();

        foreach (var tagEntry in localTaskTagChanges)
        {
            var owner = tagEntry.Entity.LocalTask;
            var ownerEntry = owner is null
                ? ChangeTracker.Entries<LocalTaskEntity>()
                    .SingleOrDefault(entry => entry.Entity.Id == tagEntry.Entity.LocalTaskId)
                : Entry(owner);
            if (ownerEntry is null || ownerEntry.State == EntityState.Detached)
            {
                throw new InvalidOperationException(
                    $"A LocalTaskEntity owner must be tracked when changing tag '{tagEntry.Entity.NormalizedName}' directly.");
            }

            TouchOwner(ownerEntry, nameof(LocalTaskEntity.LastHumanUpdatedAt));
        }

        foreach (var tagEntry in storyTagChanges)
        {
            var owner = tagEntry.Entity.StoryExtension;
            var ownerEntry = owner is null
                ? ChangeTracker.Entries<StoryExtensionEntity>()
                    .SingleOrDefault(entry =>
                        entry.Entity.CollectionId == tagEntry.Entity.CollectionId &&
                        entry.Entity.ProjectId == tagEntry.Entity.ProjectId &&
                        entry.Entity.WorkItemId == tagEntry.Entity.WorkItemId)
                : Entry(owner);
            if (ownerEntry is null || ownerEntry.State == EntityState.Detached)
            {
                throw new InvalidOperationException(
                    $"A StoryExtensionEntity owner must be tracked when changing tag '{tagEntry.Entity.NormalizedName}' directly.");
            }

            TouchOwner(ownerEntry, nameof(StoryExtensionEntity.LastHumanUpdatedAt));
        }
    }

    private void TouchOwner(EntityEntry ownerEntry, string timestampPropertyName)
    {
        if (ownerEntry.State == EntityState.Added)
        {
            return;
        }

        var timestamp = ownerEntry.Property(timestampPropertyName);
        if (timestamp.CurrentValue is DateTimeOffset current && current < _timeProvider.UtcNow)
        {
            timestamp.CurrentValue = _timeProvider.UtcNow;
        }

        timestamp.IsModified = true;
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

    private static bool IsSyncSnapshotEntity(object entity) =>
        entity is SyncRunEntity or PublishedSnapshotEntity or StagingStoryEntity or PublishedStoryEntity or
        StagingTestCaseEntity or PublishedTestCaseEntity or StagingStoryTestCaseLinkEntity or
        PublishedStoryTestCaseLinkEntity or StagingTestResultEntity or PublishedTestResultEntity;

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
