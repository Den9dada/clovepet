using ClovePet.Core.Geometry;

namespace ClovePet.Core.Skills;

/// <summary>
/// Functional category of a permission-gated Skill.
/// </summary>
public enum SkillCategory
{
    File = 0,
    Window = 1,
    Desktop = 2,
    General = 3,
}

/// <summary>
/// Entry point that triggered a Skill execution.
/// </summary>
public enum SkillTriggerSource
{
    ContextMenu = 0,
    DragAndDrop = 1,
    QuickMenu = 2,
    TrayMenu = 3,
    Brain = 4,
}

/// <summary>
/// Outcome status of a Skill execution attempt.
/// </summary>
public enum SkillExecutionStatus
{
    Succeeded = 0,
    RejectedUnauthorized = 1,
    RejectedConfirmationRequired = 2,
    NotFound = 3,
    Cancelled = 4,
    Failed = 5,
}

/// <summary>
/// Static metadata describing a registered Skill, exposed to the UI and to <c>BrainContext</c>.
/// </summary>
public sealed record SkillDescriptor(
    string Id,
    string DisplayName,
    string Description,
    SkillCategory Category,
    bool DefaultEnabled = false,
    bool RequiresUserConfirmation = true);

/// <summary>
/// Result of attempting to execute a Skill through <see cref="ISkillRegistry"/>.
/// </summary>
public sealed record SkillExecutionResult(
    SkillExecutionStatus Status,
    string Message = "")
{
    public bool IsSuccess => Status == SkillExecutionStatus.Succeeded;

    public static SkillExecutionResult Succeeded(string message = "") =>
        new(SkillExecutionStatus.Succeeded, message);

    public static SkillExecutionResult RejectedUnauthorized(string message) =>
        new(SkillExecutionStatus.RejectedUnauthorized, message);

    public static SkillExecutionResult RejectedConfirmationRequired(string message) =>
        new(SkillExecutionStatus.RejectedConfirmationRequired, message);

    public static SkillExecutionResult NotFound(string skillId) =>
        new(SkillExecutionStatus.NotFound, $"Skill '{skillId}' is not registered.");

    public static SkillExecutionResult Cancelled(string message = "Skill execution was cancelled.") =>
        new(SkillExecutionStatus.Cancelled, message);

    public static SkillExecutionResult Failed(string message) =>
        new(SkillExecutionStatus.Failed, message);
}

/// <summary>
/// Execution context passed to a Skill, including trigger source, target file paths,
/// screen coordinates, explicit confirmation state, and animation-keyframe lifecycle hooks.
/// </summary>
public sealed record SkillExecutionContext(
    SkillTriggerSource TriggerSource,
    IReadOnlyList<string> FilePaths,
    IntPoint? TriggerScreenPos = null,
    bool UserConfirmed = false,
    Func<SkillDescriptor, SkillExecutionContext, CancellationToken, ValueTask>? OnAnimationStartedAsync = null,
    Func<CancellationToken, ValueTask>? WaitForImpactKeyframeAsync = null,
    Func<SkillDescriptor, SkillExecutionResult, CancellationToken, ValueTask>? OnFeedbackAsync = null,
    CancellationToken CancellationToken = default)
{
    public static SkillExecutionContext ForUserTrigger(
        SkillTriggerSource triggerSource,
        IReadOnlyList<string>? filePaths = null,
        IntPoint? triggerScreenPos = null,
        bool userConfirmed = true,
        Func<SkillDescriptor, SkillExecutionContext, CancellationToken, ValueTask>? onAnimationStartedAsync = null,
        Func<CancellationToken, ValueTask>? waitForImpactKeyframeAsync = null,
        Func<SkillDescriptor, SkillExecutionResult, CancellationToken, ValueTask>? onFeedbackAsync = null,
        CancellationToken cancellationToken = default)
    {
        if (triggerSource == SkillTriggerSource.Brain)
        {
            throw new ArgumentException("Use ForBrainRequest for Brain-originated Skill triggers.", nameof(triggerSource));
        }

        return new SkillExecutionContext(
            TriggerSource: triggerSource,
            FilePaths: filePaths ?? Array.Empty<string>(),
            TriggerScreenPos: triggerScreenPos,
            UserConfirmed: userConfirmed,
            OnAnimationStartedAsync: onAnimationStartedAsync,
            WaitForImpactKeyframeAsync: waitForImpactKeyframeAsync,
            OnFeedbackAsync: onFeedbackAsync,
            CancellationToken: cancellationToken);
    }

    public static SkillExecutionContext ForBrainRequest(
        IReadOnlyList<string>? filePaths = null,
        IntPoint? triggerScreenPos = null,
        bool userConfirmed = false,
        Func<SkillDescriptor, SkillExecutionContext, CancellationToken, ValueTask>? onAnimationStartedAsync = null,
        Func<CancellationToken, ValueTask>? waitForImpactKeyframeAsync = null,
        Func<SkillDescriptor, SkillExecutionResult, CancellationToken, ValueTask>? onFeedbackAsync = null,
        CancellationToken cancellationToken = default) =>
        new(
            TriggerSource: SkillTriggerSource.Brain,
            FilePaths: filePaths ?? Array.Empty<string>(),
            TriggerScreenPos: triggerScreenPos,
            UserConfirmed: userConfirmed,
            OnAnimationStartedAsync: onAnimationStartedAsync,
            WaitForImpactKeyframeAsync: waitForImpactKeyframeAsync,
            OnFeedbackAsync: onFeedbackAsync,
            CancellationToken: cancellationToken);
}
