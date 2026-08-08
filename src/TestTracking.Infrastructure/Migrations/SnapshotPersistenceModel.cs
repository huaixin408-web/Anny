using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TestTracking.Infrastructure.Persistence;

#nullable disable

namespace TestTracking.Infrastructure.Migrations;

internal static class SnapshotPersistenceModel
{
    public static void Configure(ModelBuilder modelBuilder)
    {
        InitialPersistenceModel.Configure(modelBuilder);
        var run = modelBuilder.Entity<SyncRunEntity>();
        run.ToTable("SyncRuns");
        run.HasKey(value => value.RunId);
        run.Property(value => value.RunId).ValueGeneratedNever();
        run.Property(value => value.Status).HasConversion<string>().HasMaxLength(32);
        run.Property(value => value.SanitizedError).HasMaxLength(500);
        run.Property(value => value.Counts).HasMaxLength(4000).IsRequired();
        run.Property(value => value.StageCompleted).IsRequired();
        run.Property(value => value.StagedSnapshotId);
        run.Property(value => value.ConfiguredPlanIdsJson).HasMaxLength(2000).IsRequired();
        run.HasIndex(value => new { value.ConfigVersion, value.AttemptedAt }).HasDatabaseName("IX_SyncRuns_Config_AttemptedAt");
        run.HasIndex(value => value.Status).HasDatabaseName("IX_SyncRuns_Status");

        var snapshot = modelBuilder.Entity<PublishedSnapshotEntity>();
        snapshot.ToTable("PublishedSnapshots");
        snapshot.HasKey(value => value.SnapshotId);
        snapshot.Property(value => value.SnapshotId).ValueGeneratedNever();
        snapshot.Property(value => value.ConfiguredPlanIdsJson).HasMaxLength(2000).IsRequired();
        snapshot.HasIndex(value => new { value.ConfigVersion, value.PublishedAt }).HasDatabaseName("IX_PublishedSnapshots_Config_PublishedAt");
        snapshot.HasIndex(value => new { value.IsCurrent, value.PublishedAt }).HasDatabaseName("IX_PublishedSnapshots_Current_PublishedAt");
        snapshot.HasOne<SyncRunEntity>().WithMany().HasForeignKey(value => value.RunId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_PublishedSnapshots_SyncRuns");

        ConfigureStory<StagingStoryEntity>(modelBuilder, "StagingStories");
        ConfigureStory<PublishedStoryEntity>(modelBuilder, "PublishedStories");
        ConfigureCase<StagingTestCaseEntity>(modelBuilder, "StagingTestCases");
        ConfigureCase<PublishedTestCaseEntity>(modelBuilder, "PublishedTestCases");
        ConfigureLink<StagingStoryTestCaseLinkEntity>(modelBuilder, "StagingStoryTestCaseLinks");
        ConfigureLink<PublishedStoryTestCaseLinkEntity>(modelBuilder, "PublishedStoryTestCaseLinks");
        ConfigureResult<StagingTestResultEntity>(modelBuilder, "StagingTestResults");
        ConfigureResult<PublishedTestResultEntity>(modelBuilder, "PublishedTestResults");
    }

    private static void ConfigureStory<T>(ModelBuilder modelBuilder, string table) where T : SnapshotStoryEntityBase
    {
        var entity = modelBuilder.Entity<T>();
        entity.ToTable(table);
        if (typeof(T) == typeof(StagingStoryEntity))
        {
            entity.HasKey(value => new { value.RunId, value.SnapshotId, value.CollectionId, value.ProjectId, value.WorkItemId });
            entity.HasOne<SyncRunEntity>().WithMany().HasForeignKey(value => value.RunId).OnDelete(DeleteBehavior.Cascade).HasConstraintName("FK_StagingStories_SyncRuns");
        }
        else
            entity.HasKey(value => new { value.SnapshotId, value.CollectionId, value.ProjectId, value.WorkItemId });
        entity.Property(value => value.Title).HasMaxLength(200);
        entity.Property(value => value.State).HasMaxLength(100);
        entity.Property(value => value.AreaPath).HasMaxLength(500);
        entity.Property(value => value.IterationPath).HasMaxLength(500);
        entity.Property(value => value.FieldsJson).HasMaxLength(4000).IsRequired();
        entity.Property(value => value.ScopeIdsJson).HasMaxLength(4000).IsRequired();
        entity.Property(value => value.RelationsJson).HasMaxLength(8000).IsRequired();
        if (typeof(T) == typeof(StagingStoryEntity))
            entity.HasIndex(value => new { value.RunId, value.CollectionId, value.ProjectId, value.WorkItemId }).HasDatabaseName($"IX_{table}_StableKey");
        else
            entity.HasIndex(value => new { value.CollectionId, value.ProjectId, value.WorkItemId }).HasDatabaseName($"IX_{table}_StableKey");
        if (typeof(T) == typeof(PublishedStoryEntity))
            entity.HasOne<PublishedSnapshotEntity>().WithMany().HasForeignKey(value => value.SnapshotId).OnDelete(DeleteBehavior.Cascade).HasConstraintName("FK_PublishedStories_Snapshots");
    }

    private static void ConfigureCase<T>(ModelBuilder modelBuilder, string table) where T : SnapshotTestCaseEntityBase
    {
        var entity = modelBuilder.Entity<T>();
        entity.ToTable(table);
        if (typeof(T) == typeof(StagingTestCaseEntity))
        {
            entity.HasKey(value => new { value.RunId, value.SnapshotId, value.CollectionId, value.ProjectId, value.WorkItemId });
            entity.HasOne<SyncRunEntity>().WithMany().HasForeignKey(value => value.RunId).OnDelete(DeleteBehavior.Cascade).HasConstraintName("FK_StagingTestCases_SyncRuns");
        }
        else
            entity.HasKey(value => new { value.SnapshotId, value.CollectionId, value.ProjectId, value.WorkItemId });
        if (typeof(T) == typeof(StagingTestCaseEntity))
            entity.HasIndex(value => new { value.RunId, value.CollectionId, value.ProjectId, value.WorkItemId }).HasDatabaseName($"IX_{table}_StableKey");
        else
            entity.HasIndex(value => new { value.CollectionId, value.ProjectId, value.WorkItemId }).HasDatabaseName($"IX_{table}_StableKey");
        if (typeof(T) == typeof(PublishedTestCaseEntity))
            entity.HasOne<PublishedSnapshotEntity>().WithMany().HasForeignKey(value => value.SnapshotId).OnDelete(DeleteBehavior.Cascade).HasConstraintName("FK_PublishedTestCases_Snapshots");
    }

    private static void ConfigureLink<T>(ModelBuilder modelBuilder, string table) where T : SnapshotStoryTestCaseLinkEntityBase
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
            entity.HasOne<SyncRunEntity>().WithMany().HasForeignKey(value => value.RunId).OnDelete(DeleteBehavior.Cascade).HasConstraintName("FK_StagingStoryTestCaseLinks_SyncRuns");
        }
        else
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
        entity.Property(value => value.Relation).HasMaxLength(200);
        if (typeof(T) == typeof(StagingStoryTestCaseLinkEntity))
            entity.HasIndex(value => new { value.RunId, value.SnapshotId, value.TestCaseCollectionId, value.TestCaseProjectId, value.TestCaseWorkItemId }).HasDatabaseName($"IX_{table}_TestCase");
        else
            entity.HasIndex(value => new { value.SnapshotId, value.TestCaseCollectionId, value.TestCaseProjectId, value.TestCaseWorkItemId }).HasDatabaseName($"IX_{table}_TestCase");
        if (typeof(T) == typeof(PublishedStoryTestCaseLinkEntity))
            entity.HasOne<PublishedSnapshotEntity>().WithMany().HasForeignKey(value => value.SnapshotId).OnDelete(DeleteBehavior.Cascade).HasConstraintName("FK_PublishedStoryTestCaseLinks_Snapshots");
    }

    private static void ConfigureResult<T>(ModelBuilder modelBuilder, string table) where T : SnapshotTestResultEntityBase
    {
        var entity = modelBuilder.Entity<T>();
        entity.ToTable(table);
        if (typeof(T) == typeof(StagingTestResultEntity))
        {
            entity.HasKey(value => new { value.RunId, value.SnapshotId, value.CollectionId, value.ProjectId, value.TestCaseId, value.PlanId, value.ResultId });
            entity.HasOne<SyncRunEntity>().WithMany().HasForeignKey(value => value.RunId).OnDelete(DeleteBehavior.Cascade).HasConstraintName("FK_StagingTestResults_SyncRuns");
        }
        else
            entity.HasKey(value => new { value.SnapshotId, value.CollectionId, value.ProjectId, value.TestCaseId, value.PlanId, value.ResultId });
        entity.Property(value => value.Outcome).HasMaxLength(32).IsRequired();
        if (typeof(T) == typeof(StagingTestResultEntity))
            entity.HasIndex(value => new { value.RunId, value.SnapshotId, value.CollectionId, value.ProjectId, value.TestCaseId, value.CompletedDate, value.ResultId }).HasDatabaseName($"IX_{table}_Latest");
        else
            entity.HasIndex(value => new { value.SnapshotId, value.CollectionId, value.ProjectId, value.TestCaseId, value.CompletedDate, value.ResultId }).HasDatabaseName($"IX_{table}_Latest");
        if (typeof(T) == typeof(PublishedTestResultEntity))
            entity.HasOne<PublishedSnapshotEntity>().WithMany().HasForeignKey(value => value.SnapshotId).OnDelete(DeleteBehavior.Cascade).HasConstraintName("FK_PublishedTestResults_Snapshots");
    }
}
