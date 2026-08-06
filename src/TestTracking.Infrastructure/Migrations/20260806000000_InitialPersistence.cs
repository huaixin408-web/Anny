using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TestTracking.Infrastructure.Migrations;

public sealed partial class InitialPersistence : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            """
            CREATE TABLE [TrackedUsers] (
                [ImmutableId] nvarchar(200) NOT NULL,
                [DisplayName] nvarchar(200) NOT NULL,
                [Email] nvarchar(320) NOT NULL,
                [IsActive] bit NOT NULL,
                CONSTRAINT [PK_TrackedUsers] PRIMARY KEY ([ImmutableId])
            );
            CREATE INDEX [IX_TrackedUsers_Email] ON [TrackedUsers] ([Email]);

            CREATE TABLE [Projects] (
                [ProjectId] uniqueidentifier NOT NULL,
                [Name] nvarchar(200) NOT NULL,
                [IsActive] bit NOT NULL,
                CONSTRAINT [PK_Projects] PRIMARY KEY ([ProjectId])
            );
            CREATE UNIQUE INDEX [IX_Projects_Name] ON [Projects] ([Name]);

            CREATE TABLE [LocalTasks] (
                [Id] uniqueidentifier NOT NULL,
                [Title] nvarchar(200) NOT NULL,
                [TestOwnerId] nvarchar(200) NOT NULL,
                [Status] nvarchar(32) NOT NULL,
                [PercentComplete] int NOT NULL,
                [PreviousNonCompletedPercent] int NOT NULL,
                [PlannedStart] date NULL,
                [PlannedEnd] date NULL,
                [Priority] int NULL,
                [ProjectId] uniqueidentifier NOT NULL,
                [LinkedStoryCollectionId] uniqueidentifier NULL,
                [LinkedStoryProjectId] uniqueidentifier NULL,
                [LinkedStoryWorkItemId] int NULL,
                [CurrentBlockReason] nvarchar(2000) NULL,
                [Notes] nvarchar(2000) NULL,
                [CompletedAt] datetimeoffset NULL,
                [CancelledAt] datetimeoffset NULL,
                [LastHumanUpdatedAt] datetimeoffset NOT NULL,
                [IsDeleted] bit NOT NULL,
                [DeletedAt] datetimeoffset NULL,
                [RowVersion] rowversion NOT NULL,
                CONSTRAINT [PK_LocalTasks] PRIMARY KEY ([Id])
            );
            CREATE INDEX [IX_LocalTasks_ProjectId_IsDeleted] ON [LocalTasks] ([ProjectId], [IsDeleted]);
            CREATE INDEX [IX_LocalTasks_TestOwnerId] ON [LocalTasks] ([TestOwnerId]);

            CREATE TABLE [LocalTaskTags] (
                [LocalTaskId] uniqueidentifier NOT NULL,
                [NormalizedName] nvarchar(50) NOT NULL,
                [Name] nvarchar(50) NOT NULL,
                CONSTRAINT [PK_LocalTaskTags] PRIMARY KEY ([LocalTaskId], [NormalizedName]),
                CONSTRAINT [FK_LocalTaskTags_LocalTasks_LocalTaskId] FOREIGN KEY ([LocalTaskId])
                    REFERENCES [LocalTasks] ([Id]) ON DELETE CASCADE
            );
            CREATE UNIQUE INDEX [IX_LocalTaskTags_LocalTaskId_NormalizedName]
                ON [LocalTaskTags] ([LocalTaskId], [NormalizedName]);

            CREATE TABLE [StoryExtensions] (
                [CollectionId] uniqueidentifier NOT NULL,
                [ProjectId] uniqueidentifier NOT NULL,
                [WorkItemId] int NOT NULL,
                [TestOwnerId] nvarchar(200) NULL,
                [Notes] nvarchar(2000) NULL,
                [LastHumanUpdatedAt] datetimeoffset NOT NULL,
                [RowVersion] rowversion NOT NULL,
                CONSTRAINT [PK_StoryExtensions] PRIMARY KEY ([CollectionId], [ProjectId], [WorkItemId])
            );
            CREATE INDEX [IX_StoryExtensions_TestOwnerId] ON [StoryExtensions] ([TestOwnerId]);

            CREATE TABLE [StoryExtensionTags] (
                [CollectionId] uniqueidentifier NOT NULL,
                [ProjectId] uniqueidentifier NOT NULL,
                [WorkItemId] int NOT NULL,
                [NormalizedName] nvarchar(50) NOT NULL,
                [Name] nvarchar(50) NOT NULL,
                CONSTRAINT [PK_StoryExtensionTags] PRIMARY KEY ([CollectionId], [ProjectId], [WorkItemId], [NormalizedName]),
                CONSTRAINT [FK_StoryExtensionTags_StoryExtensions] FOREIGN KEY ([CollectionId], [ProjectId], [WorkItemId])
                    REFERENCES [StoryExtensions] ([CollectionId], [ProjectId], [WorkItemId]) ON DELETE CASCADE
            );
            CREATE UNIQUE INDEX [IX_StoryExtensionTags_Story_NormalizedName]
                ON [StoryExtensionTags] ([CollectionId], [ProjectId], [WorkItemId], [NormalizedName]);

            CREATE TABLE [SyncConfigurations] (
                [Id] uniqueidentifier NOT NULL,
                [ConfigVersion] uniqueidentifier NOT NULL,
                [Name] nvarchar(200) NOT NULL,
                [SecretReference] nvarchar(500) NOT NULL,
                [IsActive] bit NOT NULL,
                CONSTRAINT [PK_SyncConfigurations] PRIMARY KEY ([Id]),
                CONSTRAINT [AK_SyncConfigurations_Id_ConfigVersion] UNIQUE ([Id], [ConfigVersion])
            );
            CREATE INDEX [IX_SyncConfigurations_ConfigVersion] ON [SyncConfigurations] ([ConfigVersion]);

            CREATE TABLE [SyncScopes] (
                [Id] uniqueidentifier NOT NULL,
                [ConfigurationId] uniqueidentifier NOT NULL,
                [ConfigVersion] uniqueidentifier NOT NULL,
                [CollectionId] uniqueidentifier NOT NULL,
                [ProjectId] uniqueidentifier NOT NULL,
                [ScopeNodeId] nvarchar(200) NOT NULL,
                CONSTRAINT [PK_SyncScopes] PRIMARY KEY ([Id]),
                CONSTRAINT [FK_SyncScopes_SyncConfigurations]
                    FOREIGN KEY ([ConfigurationId], [ConfigVersion])
                    REFERENCES [SyncConfigurations] ([Id], [ConfigVersion])
            );
            CREATE UNIQUE INDEX [IX_SyncScopes_Config_Node]
                ON [SyncScopes] ([ConfigurationId], [ConfigVersion], [ScopeNodeId]);

            CREATE TABLE [TestPlanSelections] (
                [Id] uniqueidentifier NOT NULL,
                [ConfigurationId] uniqueidentifier NOT NULL,
                [ConfigVersion] uniqueidentifier NOT NULL,
                [CollectionId] uniqueidentifier NOT NULL,
                [ProjectId] uniqueidentifier NOT NULL,
                [PlanId] int NOT NULL,
                CONSTRAINT [PK_TestPlanSelections] PRIMARY KEY ([Id]),
                CONSTRAINT [FK_TestPlanSelections_SyncConfigurations]
                    FOREIGN KEY ([ConfigurationId], [ConfigVersion])
                    REFERENCES [SyncConfigurations] ([Id], [ConfigVersion])
            );
            CREATE UNIQUE INDEX [IX_TestPlanSelections_Config_Plan]
                ON [TestPlanSelections] ([ConfigurationId], [ConfigVersion], [CollectionId], [ProjectId], [PlanId]);

            CREATE TABLE [StateMappings] (
                [Id] uniqueidentifier NOT NULL,
                [ConfigurationId] uniqueidentifier NOT NULL,
                [ConfigVersion] uniqueidentifier NOT NULL,
                [TfsState] nvarchar(100) NOT NULL,
                [WorkStatus] nvarchar(32) NOT NULL,
                CONSTRAINT [PK_StateMappings] PRIMARY KEY ([Id]),
                CONSTRAINT [FK_StateMappings_SyncConfigurations]
                    FOREIGN KEY ([ConfigurationId], [ConfigVersion])
                    REFERENCES [SyncConfigurations] ([Id], [ConfigVersion])
            );
            CREATE UNIQUE INDEX [IX_StateMappings_Config_State]
                ON [StateMappings] ([ConfigurationId], [ConfigVersion], [TfsState]);

            CREATE TABLE [IdentityMappings] (
                [Id] uniqueidentifier NOT NULL,
                [ConfigurationId] uniqueidentifier NOT NULL,
                [ConfigVersion] uniqueidentifier NOT NULL,
                [TfsIdentityId] nvarchar(200) NOT NULL,
                [AdImmutableId] nvarchar(200) NOT NULL,
                CONSTRAINT [PK_IdentityMappings] PRIMARY KEY ([Id]),
                CONSTRAINT [FK_IdentityMappings_SyncConfigurations]
                    FOREIGN KEY ([ConfigurationId], [ConfigVersion])
                    REFERENCES [SyncConfigurations] ([Id], [ConfigVersion])
            );
            CREATE UNIQUE INDEX [IX_IdentityMappings_Config_Identity]
                ON [IdentityMappings] ([ConfigurationId], [ConfigVersion], [TfsIdentityId]);

            CREATE TABLE [AuditEvents] (
                [Id] bigint NOT NULL IDENTITY,
                [ObjectType] nvarchar(200) NOT NULL,
                [ObjectId] nvarchar(500) NOT NULL,
                [Operation] nvarchar(50) NOT NULL,
                [BeforeJson] nvarchar(max) NULL,
                [AfterJson] nvarchar(max) NULL,
                [ActorImmutableId] nvarchar(200) NOT NULL,
                [ActorDisplayName] nvarchar(200) NOT NULL,
                [OccurredAt] datetimeoffset NOT NULL,
                [RequestId] nvarchar(200) NOT NULL,
                CONSTRAINT [PK_AuditEvents] PRIMARY KEY ([Id])
            );
            CREATE INDEX [IX_AuditEvents_Object] ON [AuditEvents] ([ObjectType], [ObjectId], [OccurredAt]);
            CREATE INDEX [IX_AuditEvents_RequestId] ON [AuditEvents] ([RequestId]);
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            """
            DROP TABLE [AuditEvents];
            DROP TABLE [IdentityMappings];
            DROP TABLE [StateMappings];
            DROP TABLE [TestPlanSelections];
            DROP TABLE [SyncScopes];
            DROP TABLE [SyncConfigurations];
            DROP TABLE [StoryExtensionTags];
            DROP TABLE [StoryExtensions];
            DROP TABLE [LocalTaskTags];
            DROP TABLE [LocalTasks];
            DROP TABLE [Projects];
            DROP TABLE [TrackedUsers];
            """);
    }
}
