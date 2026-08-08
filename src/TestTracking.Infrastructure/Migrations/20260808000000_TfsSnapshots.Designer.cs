using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using TestTracking.Infrastructure.Persistence;

#nullable disable

namespace TestTracking.Infrastructure.Migrations;

[DbContext(typeof(TrackingDbContext))]
[Migration("20260808000000_TfsSnapshots")]
public sealed partial class TfsSnapshots
{
    protected override void BuildTargetModel(ModelBuilder modelBuilder) => SnapshotPersistenceModel.Configure(modelBuilder);
}
