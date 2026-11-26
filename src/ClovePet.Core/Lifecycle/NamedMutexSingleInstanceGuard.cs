namespace ClovePet.Core.Lifecycle;

/// <summary>
/// OS-level single-instance guard backed by a named <see cref="Mutex"/>.
/// </summary>
public sealed class NamedMutexSingleInstanceGuard : ISingleInstanceGuard
{
    public const string DefaultMutexName = @"Local\ClovePet.SingleInstance.v1";

    private readonly Mutex _mutex;
    private bool _disposed;

    public NamedMutexSingleInstanceGuard(string mutexName = DefaultMutexName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(mutexName);

        _mutex = new Mutex(initiallyOwned: true, name: mutexName, createdNew: out var createdNew);
        IsPrimaryInstance = createdNew;
    }

    public bool IsPrimaryInstance { get; }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (IsPrimaryInstance)
        {
            try
            {
                _mutex.ReleaseMutex();
            }
            catch (ApplicationException)
            {
                // Ignore if released from a different thread during shutdown.
            }
        }

        _mutex.Dispose();
    }
}
