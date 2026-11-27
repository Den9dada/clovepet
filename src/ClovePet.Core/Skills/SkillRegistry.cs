using ClovePet.Core.Shell;

namespace ClovePet.Core.Skills;

/// <summary>
/// Default <see cref="ISkillRegistry"/> backed by <see cref="PetRuntimeController"/> (SQLite persistence).
/// Rejects unauthorized or unconfirmed Skill invocations before preparation, animation, or execution.
/// </summary>
public sealed class SkillRegistry : ISkillRegistry
{
    private readonly PetRuntimeController _runtime;
    private readonly Dictionary<string, ISkill> _skills = new(StringComparer.Ordinal);
    private readonly object _gate = new();

    public SkillRegistry(PetRuntimeController runtime)
    {
        _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
    }

    public void Register(ISkill skill)
    {
        ArgumentNullException.ThrowIfNull(skill);
        ArgumentException.ThrowIfNullOrWhiteSpace(skill.Descriptor.Id);

        lock (_gate)
        {
            _skills[skill.Descriptor.Id] = skill;
        }
    }

    public bool Unregister(string skillId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(skillId);

        lock (_gate)
        {
            return _skills.Remove(skillId);
        }
    }

    public bool TryGetSkill(string skillId, out ISkill? skill)
    {
        if (string.IsNullOrWhiteSpace(skillId))
        {
            skill = null;
            return false;
        }

        lock (_gate)
        {
            return _skills.TryGetValue(skillId, out skill);
        }
    }

    public IReadOnlyList<SkillDescriptor> GetAllSkills()
    {
        lock (_gate)
        {
            return _skills.Values
                .Select(static s => s.Descriptor)
                .OrderBy(static d => d.Id, StringComparer.Ordinal)
                .ToArray();
        }
    }

    public IReadOnlyList<SkillDescriptor> GetEnabledSkills()
    {
        lock (_gate)
        {
            return _skills.Values
                .Where(s => _runtime.IsSkillEnabled(s.Descriptor.Id, s.Descriptor.DefaultEnabled))
                .Select(static s => s.Descriptor)
                .OrderBy(static d => d.Id, StringComparer.Ordinal)
                .ToArray();
        }
    }

    public bool IsSkillEnabled(string skillId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(skillId);

        var defaultEnabled = false;
        lock (_gate)
        {
            if (_skills.TryGetValue(skillId, out var skill))
            {
                defaultEnabled = skill.Descriptor.DefaultEnabled;
            }
        }

        return _runtime.IsSkillEnabled(skillId, defaultEnabled);
    }

    public void SetSkillPermission(string skillId, bool enabled)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(skillId);
        _runtime.SetSkillPermission(skillId, enabled);
    }

    public async Task<SkillExecutionResult> ExecuteAsync(string skillId, SkillExecutionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (string.IsNullOrWhiteSpace(skillId) || !TryGetSkill(skillId, out var skill) || skill is null)
        {
            return SkillExecutionResult.NotFound(skillId ?? string.Empty);
        }

        var descriptor = skill.Descriptor;

        // 1. Permission gate: unauthorized Skills are ALWAYS rejected before preparation or animation.
        if (!_runtime.IsSkillEnabled(descriptor.Id, descriptor.DefaultEnabled))
        {
            return SkillExecutionResult.RejectedUnauthorized(
                $"Skill '{descriptor.Id}' is disabled by user permission settings.");
        }

        // 2. Safety baseline: Skills requiring confirmation (e.g. file operations) cannot run
        // without explicit user confirmation (autonomous Brain requests default to unconfirmed).
        if (descriptor.RequiresUserConfirmation && !context.UserConfirmed)
        {
            return SkillExecutionResult.RejectedConfirmationRequired(
                $"Skill '{descriptor.Id}' requires explicit user confirmation before execution.");
        }

        // 3. Animation-keyframe execution lifecycle: Prepare -> Animation -> Impact -> Execute -> Feedback.
        try
        {
            context.CancellationToken.ThrowIfCancellationRequested();

            await skill.PrepareAsync(context).ConfigureAwait(false);
            context.CancellationToken.ThrowIfCancellationRequested();

            var hooks = context.AnimationHooks;
            if (hooks?.OnAnimationStartedAsync is not null)
            {
                await hooks.OnAnimationStartedAsync(descriptor, context, context.CancellationToken)
                    .ConfigureAwait(false);
                context.CancellationToken.ThrowIfCancellationRequested();
            }

            if (hooks?.WaitForImpactKeyframeAsync is not null)
            {
                await hooks.WaitForImpactKeyframeAsync(context.CancellationToken).ConfigureAwait(false);
                context.CancellationToken.ThrowIfCancellationRequested();
            }

            var result = await skill.ExecuteOnImpactAsync(context).ConfigureAwait(false);

            if (hooks?.OnFeedbackAsync is not null)
            {
                await hooks.OnFeedbackAsync(descriptor, result, context.CancellationToken).ConfigureAwait(false);
            }

            return result;
        }
        catch (OperationCanceledException)
        {
            return SkillExecutionResult.Cancelled($"Skill '{descriptor.Id}' execution was cancelled.");
        }
        catch (Exception ex)
        {
            return SkillExecutionResult.Failed($"Skill '{descriptor.Id}' failed: {ex.Message}");
        }
    }
}
