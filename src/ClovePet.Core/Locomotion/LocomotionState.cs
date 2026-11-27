namespace ClovePet.Core.Locomotion;

/// <summary>
/// Physical locomotion states for the Pet.
/// T5 adds window-edge ClimbWall, Hang, directional Pounce, and reserved Glide (for V1.1);
/// T6 (Grabbed, Thrown) extends this enum cleanly.
/// </summary>
public enum LocomotionState
{
    Idle,
    Walk,
    Run,
    Sit,
    Lie,
    Jump,
    Fall,
    ClimbWall,
    Hang,
    Pounce,
    Glide,
    Grabbed,
    Thrown,
}
