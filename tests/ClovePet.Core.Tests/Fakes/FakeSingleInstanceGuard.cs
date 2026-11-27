using ClovePet.Core.Lifecycle;

namespace ClovePet.Core.Tests.Fakes;

public sealed class FakeSingleInstanceGuard(bool isPrimaryInstance) : ISingleInstanceGuard
{
    public bool IsPrimaryInstance { get; } = isPrimaryInstance;

    public bool IsDisposed { get; private set; }

    public void Dispose() => IsDisposed = true;
}
