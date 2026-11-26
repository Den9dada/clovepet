using ClovePet.Core.Lifecycle;
using Xunit;

namespace ClovePet.Core.Tests;

public sealed class SingleInstanceGuardTests
{
    [Fact]
    public void AcquiringUniqueName_GrantsPrimaryInstance_AndBlocksSecondInstanceUntilDisposed()
    {
        var mutexName = $"Local\\ClovePet_Test_{Guid.NewGuid():N}";

        using (var first = new NamedMutexSingleInstanceGuard(mutexName))
        {
            Assert.True(first.IsPrimaryInstance);

            using var second = new NamedMutexSingleInstanceGuard(mutexName);
            Assert.False(second.IsPrimaryInstance);
        }

        using var third = new NamedMutexSingleInstanceGuard(mutexName);
        Assert.True(third.IsPrimaryInstance);
    }
}
