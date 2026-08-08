namespace TestTracking.Infrastructure.Persistence;

public sealed class PersistenceDataException : InvalidOperationException
{
    public PersistenceDataException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }
}
