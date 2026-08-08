namespace TestTracking.Tfs;

public sealed class TfsProtocolException : InvalidOperationException
{
    public TfsProtocolException(string message) : base(message)
    {
    }

    public TfsProtocolException(string message, Exception innerException) : base(message, innerException)
    {
    }
}

public sealed class TfsTimeoutException : TimeoutException
{
    public TfsTimeoutException(string message = "The TFS request timed out.") : base(message)
    {
    }
}

public sealed class SyncLeaseException : InvalidOperationException
{
    public SyncLeaseException(string message) : base(message)
    {
    }
}
