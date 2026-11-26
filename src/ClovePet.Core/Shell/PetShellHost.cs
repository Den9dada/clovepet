using ClovePet.Core.Avatar;
using ClovePet.Core.Geometry;
using ClovePet.Core.Lifecycle;
using ClovePet.Core.Platform;
using ClovePet.Core.Windowing;

namespace ClovePet.Core.Shell;

/// <summary>
/// Coordinates single-instance startup, tight-fit window anchoring, semantic Avatar intent dispatch,
/// and per-pixel click-through toggling through <see cref="IDesktopPlatform"/>.
/// </summary>
public sealed class PetShellHost : IDisposable
{
    private readonly IDesktopPlatform _platform;
    private readonly IAvatarAdapter _avatar;
    private readonly ISingleInstanceGuard _singleInstanceGuard;
    private TightFitWindowLayout _layout;
    private IntPoint _anchorWorldPosition;
    private bool _started;
    private bool _disposed;

    public PetShellHost(
        IDesktopPlatform platform,
        IAvatarAdapter avatar,
        ISingleInstanceGuard singleInstanceGuard,
        TightFitWindowLayout layout)
    {
        _platform = platform ?? throw new ArgumentNullException(nameof(platform));
        _avatar = avatar ?? throw new ArgumentNullException(nameof(avatar));
        _singleInstanceGuard = singleInstanceGuard ?? throw new ArgumentNullException(nameof(singleInstanceGuard));
        _layout = layout ?? throw new ArgumentNullException(nameof(layout));
    }

    public IntPoint CurrentAnchorWorldPosition => _anchorWorldPosition;

    public TightFitWindowLayout Layout => _layout;

    public bool TryStart()
    {
        if (!_singleInstanceGuard.IsPrimaryInstance)
        {
            return false;
        }

        var snapshot = _platform.GetSnapshot();
        var primaryMonitor = snapshot.Monitors.FirstOrDefault(m => m.IsPrimary)
            ?? snapshot.Monitors.FirstOrDefault();

        _anchorWorldPosition = primaryMonitor is not null
            ? new IntPoint(
                primaryMonitor.WorkArea.X + (primaryMonitor.WorkArea.Width / 2),
                primaryMonitor.WorkArea.Bottom)
            : new IntPoint(_layout.BottomCenterAnchor.X, _layout.BottomCenterAnchor.Y);

        _avatar.PixelScale = _layout.PixelScale;
        _platform.SetPetWindowBounds(_layout.ComputeWindowBounds(_anchorWorldPosition));
        _platform.ApplyPowerTier(PowerTier.Idle);
        _avatar.ApplyIntent(new AvatarIntent(AvatarPose.Idle, AvatarFacing.Right, AvatarExpression.Neutral));

        _started = true;
        return true;
    }

    public void DispatchIntent(AvatarIntent intent)
    {
        EnsureStarted();
        ArgumentNullException.ThrowIfNull(intent);
        _avatar.ApplyIntent(intent);
    }

    public void MoveAnchorTo(IntPoint newAnchorWorldPosition)
    {
        EnsureStarted();
        _anchorWorldPosition = newAnchorWorldPosition;
        _platform.SetPetWindowBounds(_layout.ComputeWindowBounds(_anchorWorldPosition));
    }

    public void SetPixelScale(int newPixelScale)
    {
        EnsureStarted();
        _layout = _layout.WithPixelScale(newPixelScale);
        _avatar.PixelScale = newPixelScale;
        _platform.SetPetWindowBounds(_layout.ComputeWindowBounds(_anchorWorldPosition));
    }

    public bool IsPointOnPet(IntPoint screenPointerPosition)
    {
        EnsureStarted();
        var windowBounds = _platform.GetPetWindowBounds();
        var localPoint = _layout.ScreenToLogicalCanvas(windowBounds, screenPointerPosition);
        return localPoint is not null && _avatar.IsPointOpaque(localPoint.Value);
    }

    public void UpdatePointerClickThrough(IntPoint screenPointerPosition)
    {
        _platform.SetPetWindowClickThrough(!IsPointOnPet(screenPointerPosition));
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _singleInstanceGuard.Dispose();
    }

    private void EnsureStarted()
    {
        if (!_started)
        {
            throw new InvalidOperationException("PetShellHost must be started via TryStart() first.");
        }
    }
}
