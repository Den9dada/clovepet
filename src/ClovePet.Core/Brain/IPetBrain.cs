namespace ClovePet.Core.Brain;

/// <summary>
/// Pluggable decision-making contract for the Pet (local routine scheduler or future AI Brain).
/// Receives an immutable <see cref="BrainContext"/> and returns only a semantic <see cref="BrainIntent"/>.
/// </summary>
public interface IPetBrain
{
    ValueTask<BrainIntent> DecideAsync(BrainContext context, CancellationToken ct = default);
}
