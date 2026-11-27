using ClovePet.Core.Geometry;

namespace ClovePet.Core.Avatar;

public enum AvatarPose
{
    Idle,
    Walk,
    Run,
    Sit,
    Lie,
    Sleep,
    Jump,
    Fall,
    ClimbWall,
    Hang,
    Pounce,
    Grabbed,
    Thrown,
    Glide,
    Eat,
    SkillPerform,
}

public enum AvatarFacing
{
    Left,
    Right,
}

public enum AvatarExpression
{
    Neutral,
    Happy,
    Sleepy,
    Surprised,
    Focused,
    Dizzy,
}

public sealed record AvatarIntent(
    AvatarPose Pose,
    AvatarFacing Facing,
    AvatarExpression Expression,
    IntPoint? LookTarget = null,
    string? ActionTrigger = null,
    double SwayDegrees = 0.0);
