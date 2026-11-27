using ClovePet.Core.Avatar;
using ClovePet.Core.Geometry;

namespace ClovePet.Core.Tests.Fakes;

public sealed class FakeAvatarAdapter : IAvatarAdapter
{
    private readonly PixelAlphaMask _mask;
    private int _pixelScale = 1;

    public FakeAvatarAdapter(PixelAlphaMask mask, IntPoint bottomCenterAnchor)
    {
        _mask = mask;
        BaseAvatarSize = new IntSize(mask.Width, mask.Height);
        BottomCenterAnchor = bottomCenterAnchor;
        CurrentIntent = new AvatarIntent(AvatarPose.Idle, AvatarFacing.Right, AvatarExpression.Neutral);
    }

    public IntSize BaseAvatarSize { get; }

    public int PixelScale
    {
        get => _pixelScale;
        set
        {
            if (value <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(value));
            }

            _pixelScale = value;
        }
    }

    public IntPoint BottomCenterAnchor { get; }

    public AvatarIntent CurrentIntent { get; private set; }

    public List<AvatarIntent> AppliedIntents { get; } = [];

    public void ApplyIntent(AvatarIntent intent)
    {
        CurrentIntent = intent;
        AppliedIntents.Add(intent);
    }

    public bool IsPointOpaque(IntPoint canvasLocalPoint) =>
        _mask.IsOpaqueAt(canvasLocalPoint.X, canvasLocalPoint.Y);
}
