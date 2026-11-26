namespace ClovePet.Core.Lifecycle;

/// <summary>
/// Ensures only one primary ClovePet process instance runs per user session.
/// </summary>
public interface ISingleInstanceGuard : IDisposable
{
    bool IsPrimaryInstance { get; }
}
