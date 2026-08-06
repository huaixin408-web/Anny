using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Migrations;
using TestTracking.Infrastructure.Persistence;

#nullable disable

namespace TestTracking.Infrastructure.Migrations;

[DbContext(typeof(TrackingDbContext))]
[Migration("20260806000000_InitialPersistence")]
public sealed partial class InitialPersistence
{
    protected override void BuildTargetModel(ModelBuilder modelBuilder) =>
        InitialPersistenceModel.Configure(modelBuilder);
}

internal static class InitialPersistenceModel
{
    public static void Configure(ModelBuilder modelBuilder)
    {
        modelBuilder.HasAnnotation("ProductVersion", "8.0.20");
        ConfigureUsers(modelBuilder.Entity<TrackedUserEntity>());
        ConfigureProjects(modelBuilder.Entity<ProjectEntity>());
        ConfigureLocalTasks(modelBuilder.Entity<LocalTaskEntity>());
        ConfigureStoryExtensions(modelBuilder.Entity<StoryExtensionEntity>());
        ConfigureConfiguration(modelBuilder);
        ConfigureAudit(modelBuilder.Entity<AuditEventEntity>());
    }

    private static void ConfigureUsers(EntityTypeBuilder<TrackedUserEntity> entity)
    {
        entity.ToTable("TrackedUsers");
        entity.HasKey(value => value.ImmutableId);
        entity.Property(value => value.ImmutableId).HasMaxLength(200).ValueGeneratedNever();
        entity.Property(value => value.DisplayName).HasMaxLength(200).IsRequired();
        entity.Property(value => value.Email).HasMaxLength(320).IsRequired();
        entity.HasIndex(value => value.Email).HasDatabaseName("IX_TrackedUsers_Email");
    }

    private static void ConfigureProjects(EntityTypeBuilder<ProjectEntity> entity)
    {
        entity.ToTable("Projects");
        entity.HasKey(value => value.ProjectId);
        entity.Property(value => value.ProjectId).ValueGeneratedNever();
        entity.Property(value => value.Name).HasMaxLength(200).IsRequired();
        entity.HasIndex(value => value.Name).IsUnique().HasDatabaseName("IX_Projects_Name");
    }

    private static void ConfigureLocalTasks(EntityTypeBuilder<LocalTaskEntity> entity)
    {
        entity.ToTable("LocalTasks");
        entity.HasKey(value => value.Id);
        entity.Property(value => value.Id).ValueGeneratedNever();
        entity.Property(value => value.Title).HasMaxLength(200).IsRequired();
        entity.Property(value => value.TestOwnerId).HasMaxLength(200).IsRequired();
        entity.Property(value => value.CurrentBlockReason).HasMaxLength(2000);
        entity.Property(value => value.Notes).HasMaxLength(2000);
        entity.Property(value => value.Status).HasConversion<string>().HasMaxLength(32);
        entity.Property(value => value.RowVersion).IsRowVersion();
        entity.HasQueryFilter(value => !value.IsDeleted);
        entity.HasIndex(value => new { value.ProjectId, value.IsDeleted })
            .HasDatabaseName("IX_LocalTasks_ProjectId_IsDeleted");
        entity.HasIndex(value => value.TestOwnerId).HasDatabaseName("IX_LocalTasks_TestOwnerId");

        var tag = entity.OwnsMany<LocalTaskTagEntity>(value => value.Tags);
        tag.ToTable("LocalTaskTags");
        tag.WithOwner(value => value.LocalTask)
            .HasForeignKey(value => value.LocalTaskId)
            .HasConstraintName("FK_LocalTaskTags_LocalTasks_LocalTaskId");
        tag.HasKey(value => new { value.LocalTaskId, value.NormalizedName });
        tag.Property(value => value.Name).HasMaxLength(50).IsRequired();
        tag.Property(value => value.NormalizedName).HasMaxLength(50).IsRequired();
        tag.HasIndex(value => new { value.LocalTaskId, value.NormalizedName })
            .IsUnique()
            .HasDatabaseName("IX_LocalTaskTags_LocalTaskId_NormalizedName");
    }

    private static void ConfigureStoryExtensions(EntityTypeBuilder<StoryExtensionEntity> entity)
    {
        entity.ToTable("StoryExtensions");
        entity.HasKey(value => new { value.CollectionId, value.ProjectId, value.WorkItemId });
        entity.Property(value => value.TestOwnerId).HasMaxLength(200);
        entity.Property(value => value.Notes).HasMaxLength(2000);
        entity.Property(value => value.RowVersion).IsRowVersion();
        entity.HasIndex(value => value.TestOwnerId).HasDatabaseName("IX_StoryExtensions_TestOwnerId");

        var tag = entity.OwnsMany<StoryExtensionTagEntity>(value => value.Tags);
        tag.ToTable("StoryExtensionTags");
        tag.WithOwner(value => value.StoryExtension)
            .HasForeignKey(value => new { value.CollectionId, value.ProjectId, value.WorkItemId })
            .HasConstraintName("FK_StoryExtensionTags_StoryExtensions");
        tag.HasKey(value => new { value.CollectionId, value.ProjectId, value.WorkItemId, value.NormalizedName });
        tag.Property(value => value.Name).HasMaxLength(50).IsRequired();
        tag.Property(value => value.NormalizedName).HasMaxLength(50).IsRequired();
        tag.HasIndex(value => new { value.CollectionId, value.ProjectId, value.WorkItemId, value.NormalizedName })
            .IsUnique()
            .HasDatabaseName("IX_StoryExtensionTags_Story_NormalizedName");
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
        ConfigureConfigurationForeignKey(scope, "FK_SyncScopes_SyncConfigurations");

        var plan = modelBuilder.Entity<TestPlanSelectionEntity>();
        plan.ToTable("TestPlanSelections");
        plan.HasKey(value => value.Id);
        plan.HasIndex(value => new { value.ConfigurationId, value.ConfigVersion, value.CollectionId, value.ProjectId, value.PlanId })
            .IsUnique()
            .HasDatabaseName("IX_TestPlanSelections_Config_Plan");
        ConfigureConfigurationForeignKey(plan, "FK_TestPlanSelections_SyncConfigurations");

        var state = modelBuilder.Entity<StateMappingEntity>();
        state.ToTable("StateMappings");
        state.HasKey(value => value.Id);
        state.Property(value => value.TfsState).HasMaxLength(100).IsRequired();
        state.Property(value => value.WorkStatus).HasConversion<string>().HasMaxLength(32);
        state.HasIndex(value => new { value.ConfigurationId, value.ConfigVersion, value.TfsState })
            .IsUnique()
            .HasDatabaseName("IX_StateMappings_Config_State");
        ConfigureConfigurationForeignKey(state, "FK_StateMappings_SyncConfigurations");

        var identity = modelBuilder.Entity<IdentityMappingEntity>();
        identity.ToTable("IdentityMappings");
        identity.HasKey(value => value.Id);
        identity.Property(value => value.TfsIdentityId).HasMaxLength(200).IsRequired();
        identity.Property(value => value.AdImmutableId).HasMaxLength(200).IsRequired();
        identity.HasIndex(value => new { value.ConfigurationId, value.ConfigVersion, value.TfsIdentityId })
            .IsUnique()
            .HasDatabaseName("IX_IdentityMappings_Config_Identity");
        ConfigureConfigurationForeignKey(identity, "FK_IdentityMappings_SyncConfigurations");
    }

    private static void ConfigureConfigurationForeignKey(EntityTypeBuilder<SyncScopeEntity> entity, string name) =>
        entity.HasOne<SyncConfigurationEntity>()
            .WithMany()
            .HasForeignKey(value => new { value.ConfigurationId, value.ConfigVersion })
            .HasPrincipalKey(value => new { value.Id, value.ConfigVersion })
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName(name);

    private static void ConfigureConfigurationForeignKey(EntityTypeBuilder<TestPlanSelectionEntity> entity, string name) =>
        entity.HasOne<SyncConfigurationEntity>()
            .WithMany()
            .HasForeignKey(value => new { value.ConfigurationId, value.ConfigVersion })
            .HasPrincipalKey(value => new { value.Id, value.ConfigVersion })
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName(name);

    private static void ConfigureConfigurationForeignKey(EntityTypeBuilder<StateMappingEntity> entity, string name) =>
        entity.HasOne<SyncConfigurationEntity>()
            .WithMany()
            .HasForeignKey(value => new { value.ConfigurationId, value.ConfigVersion })
            .HasPrincipalKey(value => new { value.Id, value.ConfigVersion })
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName(name);

    private static void ConfigureConfigurationForeignKey(EntityTypeBuilder<IdentityMappingEntity> entity, string name) =>
        entity.HasOne<SyncConfigurationEntity>()
            .WithMany()
            .HasForeignKey(value => new { value.ConfigurationId, value.ConfigVersion })
            .HasPrincipalKey(value => new { value.Id, value.ConfigVersion })
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName(name);

    private static void ConfigureAudit(EntityTypeBuilder<AuditEventEntity> entity)
    {
        entity.ToTable("AuditEvents");
        entity.HasKey(value => value.Id);
        entity.Property(value => value.Id).UseIdentityColumn();
        entity.Property(value => value.ObjectType).HasMaxLength(200).IsRequired();
        entity.Property(value => value.ObjectId).HasMaxLength(500).IsRequired();
        entity.Property(value => value.Operation).HasMaxLength(50).IsRequired();
        entity.Property(value => value.ActorImmutableId).HasMaxLength(200).IsRequired();
        entity.Property(value => value.ActorDisplayName).HasMaxLength(200).IsRequired();
        entity.Property(value => value.RequestId).HasMaxLength(200).IsRequired();
        entity.HasIndex(value => new { value.ObjectType, value.ObjectId, value.OccurredAt })
            .HasDatabaseName("IX_AuditEvents_Object");
        entity.HasIndex(value => value.RequestId).HasDatabaseName("IX_AuditEvents_RequestId");
    }
}
