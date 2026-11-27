using ClovePet.Core.Geometry;

namespace ClovePet.Core.Avatar;

/// <summary>
/// Decoupled visual presentation contract for the Pet's Avatar (pixel-art, 2D skeletal,
/// Live2D, or 3D), driven purely by semantic pose/expression/facing intents.
/// </summary>
public interface IAvatarAdapter
{
    IntSize BaseAvatarSize { get; }

    int PixelScale { get; set; }

    IntPoint BottomCenterAnchor { get; }

    AvatarIntent CurrentIntent { get; }

    void ApplyIntent(AvatarIntent intent);

    bool IsPointOpaque(IntPoint canvasLocalPoint);
}
