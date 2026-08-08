using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using TestTracking.Tfs;

namespace TestTracking.Infrastructure.Persistence;

/// <summary>
/// Holds <c>sp_getapplock</c> on a connection/transaction dedicated to the lease.
/// It never uses the coordinator's DbContext, so disposing the lease cannot roll back
/// staging or publication work.
/// </summary>
public sealed class SqlServerSyncLeaseProvider : ISyncLeaseProvider
{
    private readonly IDbContextFactory<TrackingDbContext> _contextFactory;
    private readonly string _resourcePrefix;

    public SqlServerSyncLeaseProvider(
        IDbContextFactory<TrackingDbContext> contextFactory,
        string resourcePrefix = "TestTracking.Sync")
    {
        _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
        _resourcePrefix = string.IsNullOrWhiteSpace(resourcePrefix) ? "TestTracking.Sync" : resourcePrefix.Trim();
    }

    public async Task<ISyncLease> AcquireAsync(Guid configurationId, CancellationToken cancellationToken = default)
    {
        var leaseContext = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        IDbContextTransaction? transaction = null;
        try
        {
            transaction = await leaseContext.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            await using var command = leaseContext.Database.GetDbConnection().CreateCommand();
            command.Transaction = transaction.GetDbTransaction();
            command.CommandType = CommandType.Text;
            command.CommandText = "DECLARE @result int; EXEC @result = sp_getapplock @Resource = @resource, @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = 0; SELECT @result;";
            var parameter = command.CreateParameter();
            parameter.ParameterName = "@resource";
            parameter.Value = $"{_resourcePrefix}:{configurationId:N}";
            command.Parameters.Add(parameter);
            var raw = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
            var result = Convert.ToInt32(raw, System.Globalization.CultureInfo.InvariantCulture);
            if (SqlServerSyncLeaseResultMapper.Map(result, cancellationToken.IsCancellationRequested) == SqlApplockOutcome.Skipped)
            {
                await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                await transaction.DisposeAsync().ConfigureAwait(false);
                await leaseContext.DisposeAsync().ConfigureAwait(false);
                return new SqlLease(false, null, null);
            }

            return new SqlLease(true, leaseContext, transaction);
        }
        catch
        {
            if (transaction is not null)
            {
                await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                await transaction.DisposeAsync().ConfigureAwait(false);
            }

            await leaseContext.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private sealed class SqlLease(
        bool acquired,
        TrackingDbContext? leaseContext,
        IDbContextTransaction? transaction) : ISyncLease
    {
        private int _disposed;
        public bool Acquired => acquired;

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            try
            {
                if (transaction is not null)
                {
                    await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                    await transaction.DisposeAsync().ConfigureAwait(false);
                }
            }
            finally
            {
                if (leaseContext is not null)
                {
                    await leaseContext.DisposeAsync().ConfigureAwait(false);
                }
            }
        }
    }
}

public enum SqlApplockOutcome
{
    Acquired,
    Skipped,
}

public static class SqlServerSyncLeaseResultMapper
{
    public static SqlApplockOutcome Map(int result, bool callerCancellation)
    {
        return result switch
        {
            >= 0 => SqlApplockOutcome.Acquired,
            -1 => SqlApplockOutcome.Skipped,
            -2 when callerCancellation => throw new OperationCanceledException(),
            -2 => throw new SyncLeaseException("SQL_APPLOCK_CANCELLED"),
            _ => throw new SyncLeaseException($"SQL_APPLOCK_{result}"),
        };
    }
}
