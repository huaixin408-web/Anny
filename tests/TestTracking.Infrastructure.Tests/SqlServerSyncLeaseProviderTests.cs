using TestTracking.Infrastructure.Persistence;
using TestTracking.Tfs;

namespace TestTracking.Infrastructure.Tests;

public sealed class SqlServerSyncLeaseProviderTests
{
    [Fact]
    public void Maps_timeout_to_skipped()
    {
        Assert.Equal(SqlApplockOutcome.Skipped, SqlServerSyncLeaseResultMapper.Map(-1, callerCancellation: false));
    }

    [Fact]
    public void Maps_cancellation_to_caller_cancellation_or_failure()
    {
        Assert.Throws<OperationCanceledException>(() => SqlServerSyncLeaseResultMapper.Map(-2, callerCancellation: true));
        var error = Assert.Throws<SyncLeaseException>(() => SqlServerSyncLeaseResultMapper.Map(-2, callerCancellation: false));
        Assert.Equal("SQL_APPLOCK_CANCELLED", error.Message);
    }

    [Fact]
    public void Maps_deadlock_and_unknown_codes_to_lease_failures()
    {
        Assert.Equal("SQL_APPLOCK_-3", Assert.Throws<SyncLeaseException>(() => SqlServerSyncLeaseResultMapper.Map(-3, false)).Message);
        Assert.Equal("SQL_APPLOCK_-999", Assert.Throws<SyncLeaseException>(() => SqlServerSyncLeaseResultMapper.Map(-999, false)).Message);
    }
}
