using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using TestTracking.Infrastructure.Persistence;

#nullable disable

namespace TestTracking.Infrastructure.Migrations;

[Migration("20260808010000_LocalTaskProjectNullable")]
 [DbContext(typeof(TrackingDbContext))]
public sealed partial class LocalTaskProjectNullable : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AlterColumn<Guid>(
            name: "ProjectId",
            table: "LocalTasks",
            type: "uniqueidentifier",
            nullable: true,
            oldClrType: typeof(Guid),
            oldType: "uniqueidentifier");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("IF EXISTS (SELECT 1 FROM [LocalTasks] WHERE [ProjectId] IS NULL) THROW 51000, 'Cannot make LocalTasks.ProjectId required while independent tasks exist.', 1;");
        migrationBuilder.AlterColumn<Guid>(
            name: "ProjectId",
            table: "LocalTasks",
            type: "uniqueidentifier",
            nullable: false,
            oldClrType: typeof(Guid),
            oldType: "uniqueidentifier",
            oldNullable: true);
    }
}

public sealed partial class LocalTaskProjectNullable
{
    protected override void BuildTargetModel(ModelBuilder modelBuilder) => SnapshotPersistenceModel.Configure(modelBuilder);
}
