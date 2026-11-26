namespace ClovePet.Core.Locomotion;

/// <summary>
/// Physical locomotion states for the Pet.
/// V1 surface states are defined here; T5 (ClimbWall, Hang, Pounce, Glide)
/// and T6 (Grabbed, Thrown) extend this enum cleanly.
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
    Grabbed,
    Thrown,
}
