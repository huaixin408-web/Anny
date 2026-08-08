using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using TestTracking.Tfs;

namespace TestTracking.Infrastructure.Persistence;

/// <summary>Acquires an application lock owned by a SQL transaction.</summary>
public sealed class SqlServerSyncLeaseProvider : ISyncLeaseProvider
{
    private readonly TrackingDbContext _context;
    private readonly string _resourcePrefix;

    public SqlServerSyncLeaseProvider(TrackingDbContext context, string resourcePrefix = "TestTracking.Sync")
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _resourcePrefix = string.IsNullOrWhiteSpace(resourcePrefix) ? "TestTracking.Sync" : resourcePrefix.Trim();
    }

    public async Task<ISyncLease> AcquireAsync(Guid configurationId, CancellationToken cancellationToken = default)
    {
        var transaction = await _context.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var connection = _context.Database.GetDbConnection();
            await using var command = connection.CreateCommand();
            command.Transaction = transaction.GetDbTransaction();
            command.CommandType = CommandType.Text;
            command.CommandText = "DECLARE @result int; EXEC @result = sp_getapplock @Resource = @resource, @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = 0; SELECT @result;";
            var parameter = command.CreateParameter();
            parameter.ParameterName = "@resource";
            parameter.Value = $"{_resourcePrefix}:{configurationId:N}";
            command.Parameters.Add(parameter);
            var raw = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
            var result = Convert.ToInt32(raw, System.Globalization.CultureInfo.InvariantCulture);
            if (result < 0)
            {
                await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
                await transaction.DisposeAsync().ConfigureAwait(false);
                return new SqlLease(false, null);
            }

            return new SqlLease(true, transaction);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            await transaction.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private sealed class SqlLease(bool acquired, IDbContextTransaction? transaction) : ISyncLease
    {
        private int _disposed;
        public bool Acquired => acquired;

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0 || transaction is null)
            {
                return;
            }

            try
            {
                await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            }
            finally
            {
                await transaction.DisposeAsync().ConfigureAwait(false);
            }
        }
    }
}
