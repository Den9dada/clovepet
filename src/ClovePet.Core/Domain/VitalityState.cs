namespace ClovePet.Core.Domain;

/// <summary>
/// The Pet's three lightweight internal dimensions—Energy, Hunger, and Mood—that gently bias
/// autonomous Behaviors without punitive failure states.
/// </summary>
public sealed record VitalityState(
    double Energy,
    double Hunger,
    double Mood,
    DateTimeOffset UpdatedAtUtc)
{
    public const double MinValue = 0.0;
    public const double MaxValue = 100.0;

    public static VitalityState Default(DateTimeOffset? updatedAtUtc = null) =>
        new(MaxValue, MaxValue, MaxValue, updatedAtUtc ?? DateTimeOffset.UtcNow);

    public static VitalityState Create(
        double energy,
        double hunger,
        double mood,
        DateTimeOffset? updatedAtUtc = null) =>
        new(
            Math.Clamp(energy, MinValue, MaxValue),
            Math.Clamp(hunger, MinValue, MaxValue),
            Math.Clamp(mood, MinValue, MaxValue),
            updatedAtUtc ?? DateTimeOffset.UtcNow);
}
