namespace ClovePet.Core.Skills;

/// <summary>
/// Central Skill registry and permission governance boundary.
/// Enforces persisted per-Skill permissions, confirmation safety rules, and
/// animation-keyframe execution ordering before any real OS or file side effect occurs.
/// </summary>
public interface ISkillRegistry
{
    void Register(ISkill skill);

    bool Unregister(string skillId);

    bool TryGetSkill(string skillId, out ISkill? skill);

    IReadOnlyList<SkillDescriptor> GetAllSkills();

    IReadOnlyList<SkillDescriptor> GetEnabledSkills();

    bool IsSkillEnabled(string skillId);

    void SetSkillPermission(string skillId, bool enabled);

    Task<SkillExecutionResult> ExecuteAsync(string skillId, SkillExecutionContext context);
}
