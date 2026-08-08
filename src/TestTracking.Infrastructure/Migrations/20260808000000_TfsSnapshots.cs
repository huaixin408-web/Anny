using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TestTracking.Infrastructure.Migrations;

public sealed partial class TfsSnapshots : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            """
            CREATE TABLE [SyncRuns] (
                [RunId] uniqueidentifier NOT NULL,
                [ConfigVersion] uniqueidentifier NOT NULL,
                [AttemptedAt] datetimeoffset NOT NULL,
                [CompletedAt] datetimeoffset NULL,
                [Status] nvarchar(32) NOT NULL, [StageCompleted] bit NOT NULL, [StagedSnapshotId] uniqueidentifier NULL, [ConfiguredPlanIdsJson] nvarchar(2000) NOT NULL,
                [SanitizedError] nvarchar(500) NULL,
                [Counts] nvarchar(4000) NOT NULL,
                CONSTRAINT [PK_SyncRuns] PRIMARY KEY ([RunId])
            );
            CREATE INDEX [IX_SyncRuns_Config_AttemptedAt] ON [SyncRuns] ([ConfigVersion], [AttemptedAt]);
            CREATE INDEX [IX_SyncRuns_Status] ON [SyncRuns] ([Status]);

            CREATE TABLE [PublishedSnapshots] (
                [SnapshotId] uniqueidentifier NOT NULL,
                [RunId] uniqueidentifier NOT NULL,
                [ConfigVersion] uniqueidentifier NOT NULL,
                [PublishedAt] datetimeoffset NOT NULL,
                [IsCurrent] bit NOT NULL,
                [IsPrevious] bit NOT NULL, [ConfiguredPlanIdsJson] nvarchar(2000) NOT NULL,
                CONSTRAINT [PK_PublishedSnapshots] PRIMARY KEY ([SnapshotId]),
                CONSTRAINT [FK_PublishedSnapshots_SyncRuns] FOREIGN KEY ([RunId]) REFERENCES [SyncRuns] ([RunId]) ON DELETE NO ACTION
            );
            CREATE INDEX [IX_PublishedSnapshots_Config_PublishedAt] ON [PublishedSnapshots] ([ConfigVersion], [PublishedAt]);
            CREATE INDEX [IX_PublishedSnapshots_Current_PublishedAt] ON [PublishedSnapshots] ([IsCurrent], [PublishedAt]);

            CREATE TABLE [StagingStories] (
                [SnapshotId] uniqueidentifier NOT NULL, [RunId] uniqueidentifier NOT NULL, [CollectionId] uniqueidentifier NOT NULL, [ProjectId] uniqueidentifier NOT NULL, [WorkItemId] int NOT NULL,
                [Title] nvarchar(200) NULL, [State] nvarchar(100) NULL, [AreaPath] nvarchar(500) NULL, [IterationPath] nvarchar(500) NULL,
                [ChangedDate] datetimeoffset NULL, [EnteredMappedCompletedAt] datetimeoffset NULL, [IsHistorical] bit NOT NULL, [FieldsJson] nvarchar(4000) NOT NULL, [ScopeIdsJson] nvarchar(4000) NOT NULL, [IterationStartDate] date NULL, [IterationFinishDate] date NULL, [RelationsJson] nvarchar(8000) NOT NULL,
                CONSTRAINT [PK_StagingStories] PRIMARY KEY ([RunId], [SnapshotId], [CollectionId], [ProjectId], [WorkItemId]),
                CONSTRAINT [FK_StagingStories_SyncRuns] FOREIGN KEY ([RunId]) REFERENCES [SyncRuns] ([RunId]) ON DELETE CASCADE
            );
            CREATE INDEX [IX_StagingStories_StableKey] ON [StagingStories] ([RunId], [CollectionId], [ProjectId], [WorkItemId]);

            CREATE TABLE [PublishedStories] (
                [SnapshotId] uniqueidentifier NOT NULL, [RunId] uniqueidentifier NOT NULL, [CollectionId] uniqueidentifier NOT NULL, [ProjectId] uniqueidentifier NOT NULL, [WorkItemId] int NOT NULL,
                [Title] nvarchar(200) NULL, [State] nvarchar(100) NULL, [AreaPath] nvarchar(500) NULL, [IterationPath] nvarchar(500) NULL,
                [ChangedDate] datetimeoffset NULL, [EnteredMappedCompletedAt] datetimeoffset NULL, [IsHistorical] bit NOT NULL, [FieldsJson] nvarchar(4000) NOT NULL, [ScopeIdsJson] nvarchar(4000) NOT NULL, [IterationStartDate] date NULL, [IterationFinishDate] date NULL, [RelationsJson] nvarchar(8000) NOT NULL,
                CONSTRAINT [PK_PublishedStories] PRIMARY KEY ([SnapshotId], [CollectionId], [ProjectId], [WorkItemId]),
                CONSTRAINT [FK_PublishedStories_Snapshots] FOREIGN KEY ([SnapshotId]) REFERENCES [PublishedSnapshots] ([SnapshotId]) ON DELETE CASCADE
            );
            CREATE INDEX [IX_PublishedStories_StableKey] ON [PublishedStories] ([CollectionId], [ProjectId], [WorkItemId]);

            CREATE TABLE [StagingTestCases] (
                [SnapshotId] uniqueidentifier NOT NULL, [RunId] uniqueidentifier NOT NULL, [CollectionId] uniqueidentifier NOT NULL, [ProjectId] uniqueidentifier NOT NULL, [WorkItemId] int NOT NULL, [IsHistorical] bit NOT NULL,
                CONSTRAINT [PK_StagingTestCases] PRIMARY KEY ([RunId], [SnapshotId], [CollectionId], [ProjectId], [WorkItemId]),
                CONSTRAINT [FK_StagingTestCases_SyncRuns] FOREIGN KEY ([RunId]) REFERENCES [SyncRuns] ([RunId]) ON DELETE CASCADE
            );
            CREATE INDEX [IX_StagingTestCases_StableKey] ON [StagingTestCases] ([RunId], [CollectionId], [ProjectId], [WorkItemId]);

            CREATE TABLE [PublishedTestCases] (
                [SnapshotId] uniqueidentifier NOT NULL, [RunId] uniqueidentifier NOT NULL, [CollectionId] uniqueidentifier NOT NULL, [ProjectId] uniqueidentifier NOT NULL, [WorkItemId] int NOT NULL, [IsHistorical] bit NOT NULL,
                CONSTRAINT [PK_PublishedTestCases] PRIMARY KEY ([SnapshotId], [CollectionId], [ProjectId], [WorkItemId]),
                CONSTRAINT [FK_PublishedTestCases_Snapshots] FOREIGN KEY ([SnapshotId]) REFERENCES [PublishedSnapshots] ([SnapshotId]) ON DELETE CASCADE
            );
            CREATE INDEX [IX_PublishedTestCases_StableKey] ON [PublishedTestCases] ([CollectionId], [ProjectId], [WorkItemId]);

            CREATE TABLE [StagingStoryTestCaseLinks] (
                [SnapshotId] uniqueidentifier NOT NULL, [RunId] uniqueidentifier NOT NULL, [StoryCollectionId] uniqueidentifier NOT NULL, [StoryProjectId] uniqueidentifier NOT NULL, [StoryWorkItemId] int NOT NULL,
                [TestCaseCollectionId] uniqueidentifier NOT NULL, [TestCaseProjectId] uniqueidentifier NOT NULL, [TestCaseWorkItemId] int NOT NULL, [Relation] nvarchar(200) NULL,
                CONSTRAINT [PK_StagingStoryTestCaseLinks] PRIMARY KEY ([RunId], [SnapshotId], [StoryCollectionId], [StoryProjectId], [StoryWorkItemId], [TestCaseCollectionId], [TestCaseProjectId], [TestCaseWorkItemId]),
                CONSTRAINT [FK_StagingStoryTestCaseLinks_SyncRuns] FOREIGN KEY ([RunId]) REFERENCES [SyncRuns] ([RunId]) ON DELETE CASCADE
            );
            CREATE INDEX [IX_StagingStoryTestCaseLinks_TestCase] ON [StagingStoryTestCaseLinks] ([RunId], [SnapshotId], [TestCaseCollectionId], [TestCaseProjectId], [TestCaseWorkItemId]);

            CREATE TABLE [PublishedStoryTestCaseLinks] (
                [SnapshotId] uniqueidentifier NOT NULL, [RunId] uniqueidentifier NOT NULL, [StoryCollectionId] uniqueidentifier NOT NULL, [StoryProjectId] uniqueidentifier NOT NULL, [StoryWorkItemId] int NOT NULL,
                [TestCaseCollectionId] uniqueidentifier NOT NULL, [TestCaseProjectId] uniqueidentifier NOT NULL, [TestCaseWorkItemId] int NOT NULL, [Relation] nvarchar(200) NULL,
                CONSTRAINT [PK_PublishedStoryTestCaseLinks] PRIMARY KEY ([SnapshotId], [StoryCollectionId], [StoryProjectId], [StoryWorkItemId], [TestCaseCollectionId], [TestCaseProjectId], [TestCaseWorkItemId]),
                CONSTRAINT [FK_PublishedStoryTestCaseLinks_Snapshots] FOREIGN KEY ([SnapshotId]) REFERENCES [PublishedSnapshots] ([SnapshotId]) ON DELETE CASCADE
            );
            CREATE INDEX [IX_PublishedStoryTestCaseLinks_TestCase] ON [PublishedStoryTestCaseLinks] ([SnapshotId], [TestCaseCollectionId], [TestCaseProjectId], [TestCaseWorkItemId]);

            CREATE TABLE [StagingTestResults] (
                [SnapshotId] uniqueidentifier NOT NULL, [RunId] uniqueidentifier NOT NULL, [CollectionId] uniqueidentifier NOT NULL, [ProjectId] uniqueidentifier NOT NULL, [TestCaseId] int NOT NULL, [PlanId] int NOT NULL, [ResultId] bigint NOT NULL,
                [Outcome] nvarchar(32) NOT NULL, [CompletedDate] datetimeoffset NULL,
                CONSTRAINT [PK_StagingTestResults] PRIMARY KEY ([RunId], [SnapshotId], [CollectionId], [ProjectId], [TestCaseId], [PlanId], [ResultId]),
                CONSTRAINT [FK_StagingTestResults_SyncRuns] FOREIGN KEY ([RunId]) REFERENCES [SyncRuns] ([RunId]) ON DELETE CASCADE
            );
            CREATE INDEX [IX_StagingTestResults_Latest] ON [StagingTestResults] ([RunId], [SnapshotId], [CollectionId], [ProjectId], [TestCaseId], [CompletedDate], [ResultId]);

            CREATE TABLE [PublishedTestResults] (
                [SnapshotId] uniqueidentifier NOT NULL, [RunId] uniqueidentifier NOT NULL, [CollectionId] uniqueidentifier NOT NULL, [ProjectId] uniqueidentifier NOT NULL, [TestCaseId] int NOT NULL, [PlanId] int NOT NULL, [ResultId] bigint NOT NULL,
                [Outcome] nvarchar(32) NOT NULL, [CompletedDate] datetimeoffset NULL,
                CONSTRAINT [PK_PublishedTestResults] PRIMARY KEY ([SnapshotId], [CollectionId], [ProjectId], [TestCaseId], [PlanId], [ResultId]),
                CONSTRAINT [FK_PublishedTestResults_Snapshots] FOREIGN KEY ([SnapshotId]) REFERENCES [PublishedSnapshots] ([SnapshotId]) ON DELETE CASCADE
            );
            CREATE INDEX [IX_PublishedTestResults_Latest] ON [PublishedTestResults] ([SnapshotId], [CollectionId], [ProjectId], [TestCaseId], [CompletedDate], [ResultId]);
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            """
            DROP TABLE [PublishedTestResults]; DROP TABLE [StagingTestResults];
            DROP TABLE [PublishedStoryTestCaseLinks]; DROP TABLE [StagingStoryTestCaseLinks];
            DROP TABLE [PublishedTestCases]; DROP TABLE [StagingTestCases];
            DROP TABLE [PublishedStories]; DROP TABLE [StagingStories];
            DROP TABLE [PublishedSnapshots]; DROP TABLE [SyncRuns];
            """);
    }
}
