using ClovePet.Core.Avatar;
using ClovePet.Core.Domain;
using ClovePet.Core.Geometry;
using ClovePet.Core.Locomotion;
using ClovePet.Core.Platform;
using ClovePet.Core.Skills;

namespace ClovePet.Core.Brain;

/// <summary>
/// Immutable perception and state snapshot passed to <see cref="IPetBrain"/>.
/// Contains zero OS handles or side-effecting services.
/// </summary>
public sealed record BrainContext(
    DesktopSnapshot DesktopSnapshot,
    VitalityState VitalityState,
    DateTimeOffset CurrentTime,
    AutonomyMode AutonomyMode,
    LocomotionState LocomotionState,
    IntPoint PetAnchor,
    IReadOnlyList<SkillDescriptor> AvailableSkills,
    bool IsFullscreenBackoff);

/// <summary>
/// Semantic decision categories that a Brain may emit.
/// </summary>
public enum BrainIntentKind
{
    None = 0,
    StayIdle = 1,
    WalkTo = 2,
    JumpTo = 3,
    ClimbWindow = 4,
    PounceTo = 5,
    RestOrSleep = 6,
    InvokeSkill = 7,
    Speak = 8,
}

/// <summary>
/// Pure semantic intent returned by <see cref="IPetBrain"/>.
/// The Brain never performs OS, Win32, or filesystem mutations directly.
/// </summary>
public sealed record BrainIntent(
    BrainIntentKind Kind,
    IntPoint? TargetPoint = null,
    nint? TargetWindowHandle = null,
    string? SkillId = null,
    IReadOnlyList<string>? FilePaths = null,
    string? Utterance = null,
    AvatarExpression? Expression = null)
{
    public static BrainIntent None() => new(BrainIntentKind.None);

    public static BrainIntent StayIdle(AvatarExpression expression = AvatarExpression.Neutral) =>
        new(BrainIntentKind.StayIdle, Expression: expression);

    public static BrainIntent WalkTo(IntPoint targetPoint, AvatarExpression expression = AvatarExpression.Neutral) =>
        new(BrainIntentKind.WalkTo, TargetPoint: targetPoint, Expression: expression);

    public static BrainIntent JumpTo(IntPoint targetPoint, AvatarExpression expression = AvatarExpression.Happy) =>
        new(BrainIntentKind.JumpTo, TargetPoint: targetPoint, Expression: expression);

    public static BrainIntent ClimbWindow(nint windowHandle, AvatarExpression expression = AvatarExpression.Focused) =>
        new(BrainIntentKind.ClimbWindow, TargetWindowHandle: windowHandle, Expression: expression);

    public static BrainIntent PounceTo(IntPoint targetPoint, AvatarExpression expression = AvatarExpression.Focused) =>
        new(BrainIntentKind.PounceTo, TargetPoint: targetPoint, Expression: expression);

    public static BrainIntent RestOrSleep(AvatarExpression expression = AvatarExpression.Sleepy) =>
        new(BrainIntentKind.RestOrSleep, Expression: expression);

    public static BrainIntent InvokeSkill(
        string skillId,
        IReadOnlyList<string>? filePaths = null,
        IntPoint? targetPoint = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(skillId);
        return new(
            BrainIntentKind.InvokeSkill,
            TargetPoint: targetPoint,
            SkillId: skillId,
            FilePaths: filePaths ?? Array.Empty<string>());
    }

    public static BrainIntent Speak(string utterance, AvatarExpression expression = AvatarExpression.Happy)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(utterance);
        return new(BrainIntentKind.Speak, Utterance: utterance, Expression: expression);
    }
}
