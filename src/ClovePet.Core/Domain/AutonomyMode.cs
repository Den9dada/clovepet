namespace ClovePet.Core.Domain;

/// <summary>
/// User-selected policy governing how freely the Pet may move and interact with the desktop
/// without interrupting the user's focus.
/// </summary>
public enum AutonomyMode
{
    Free = 0,
    Quiet = 1,
    Focus = 2
}
