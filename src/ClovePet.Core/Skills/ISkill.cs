namespace ClovePet.Core.Skills;

/// <summary>
/// A permission-gated capability that causes real side effects on the user's operating system
/// or data, paired with an expressive animation lifecycle (Prepare -> Animation -> Impact -> Feedback).
/// </summary>
public interface ISkill
{
    SkillDescriptor Descriptor { get; }

    ValueTask PrepareAsync(SkillExecutionContext context);

    ValueTask<SkillExecutionResult> ExecuteOnImpactAsync(SkillExecutionContext context);
}
