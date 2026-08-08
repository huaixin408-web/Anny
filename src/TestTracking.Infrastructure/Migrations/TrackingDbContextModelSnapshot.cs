using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using TestTracking.Infrastructure.Persistence;

#nullable disable

namespace TestTracking.Infrastructure.Migrations;

[DbContext(typeof(TrackingDbContext))]
public sealed class TrackingDbContextModelSnapshot : ModelSnapshot
{
    protected override void BuildModel(ModelBuilder modelBuilder) =>
        SnapshotPersistenceModel.Configure(modelBuilder);
}
