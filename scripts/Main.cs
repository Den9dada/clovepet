using System;
using ClovePet.Avatar;
using ClovePet.Core.Avatar;
using ClovePet.Core.Geometry;
using ClovePet.Core.Lifecycle;
using ClovePet.Core.Perception;
using ClovePet.Core.Power;
using ClovePet.Core.Windowing;
using ClovePet.Platform.Win32;
using Godot;

namespace ClovePet;

/// <summary>
/// Godot 4.7 shell entry point: enforces single-instance execution, configures the tight-fit
/// borderless transparent tool window, wires Win32 event-driven desktop perception and
/// three-tier dynamic power governance, anchors the PixelArtAvatarAdapter, and updates
/// per-pixel mouse click-through.
/// </summary>
public partial class Main : Node2D
{
    private NamedMutexSingleInstanceGuard? _singleInstanceGuard;
    private Win32DesktopPlatform? _desktopPlatform;
    private DesktopSnapshotService? _snapshotService;
    private PowerGovernor? _powerGovernor;
    private PixelArtAvatarAdapter? _avatar;
    private TightFitWindowLayout _layout = new(
        TightFitWindowLayout.DefaultLogicalCanvasSize,
        TightFitWindowLayout.DefaultBottomCenterAnchor,
        pixelScale: 1);
    private nint _nativeWindowHandle;
    private bool? _lastClickThroughState;
    private PetActivityState _activityState = PetActivityState.Idle;

    public override void _Ready()
    {
        _singleInstanceGuard = new NamedMutexSingleInstanceGuard();
        if (!_singleInstanceGuard.IsPrimaryInstance)
        {
            GD.Print("ClovePet is already running; exiting duplicate instance cleanly.");
            GetTree().Quit(0);
            return;
        }

        ConfigureTightFitWindow();

        _desktopPlatform = new Win32DesktopPlatform(_nativeWindowHandle);
        _desktopPlatform.ApplyPowerTier(Core.Platform.PowerTier.Idle);
        _snapshotService = new DesktopSnapshotService(_desktopPlatform);
        _powerGovernor = new PowerGovernor(_desktopPlatform);
        _powerGovernor.Update(_activityState, _snapshotService.CurrentSnapshot);

        _avatar = GetNode<PixelArtAvatarAdapter>("PixelArtAvatar");
        _avatar.ApplyIntent(new AvatarIntent(AvatarPose.Idle, AvatarFacing.Right, AvatarExpression.Neutral));

        PositionOnPrimaryWorkArea();
    }

    public override void _Process(double delta)
    {
        _desktopPlatform?.PumpEvents(delta);
        if (_snapshotService is not null)
        {
            _snapshotService.Tick(TimeSpan.FromSeconds(delta));
            _powerGovernor?.Update(_activityState, _snapshotService.CurrentSnapshot);
        }

        if (_avatar is null || _nativeWindowHandle == 0)
        {
            return;
        }

        if (!Win32WindowStyles.TryGetCursorScreenPosition(out var cursorScreenPos))
        {
            return;
        }

        var windowBounds = _desktopPlatform?.GetPetWindowBounds()
            ?? new IntRect(
                DisplayServer.WindowGetPosition().X,
                DisplayServer.WindowGetPosition().Y,
                DisplayServer.WindowGetSize().X,
                DisplayServer.WindowGetSize().Y);

        var localPoint = _layout.ScreenToLogicalCanvas(windowBounds, cursorScreenPos);
        var isOpaque = localPoint is not null && _avatar.IsPointOpaque(localPoint.Value);
        var shouldClickThrough = !isOpaque;

        if (_lastClickThroughState != shouldClickThrough)
        {
            _lastClickThroughState = shouldClickThrough;
            if (_desktopPlatform is not null)
            {
                _desktopPlatform.SetPetWindowClickThrough(shouldClickThrough);
            }
            else
            {
                Win32WindowStyles.SetClickThrough(_nativeWindowHandle, shouldClickThrough);
            }
        }
    }

    public override void _ExitTree()
    {
        _snapshotService?.Dispose();
        _snapshotService = null;

        _desktopPlatform?.Dispose();
        _desktopPlatform = null;

        _singleInstanceGuard?.Dispose();
        _singleInstanceGuard = null;
    }

    private void ConfigureTightFitWindow()
    {
        GetTree().Root.TransparentBg = true;
        DisplayServer.WindowSetFlag(DisplayServer.WindowFlags.Borderless, true);
        DisplayServer.WindowSetFlag(DisplayServer.WindowFlags.AlwaysOnTop, true);
        DisplayServer.WindowSetFlag(DisplayServer.WindowFlags.Transparent, true);
        DisplayServer.WindowSetSize(new Vector2I(_layout.WindowSize.Width, _layout.WindowSize.Height));

        _nativeWindowHandle = (nint)DisplayServer.WindowGetNativeHandle(DisplayServer.HandleType.WindowHandle);
        Win32WindowStyles.ApplyToolWindowStyle(_nativeWindowHandle);
    }

    private void PositionOnPrimaryWorkArea()
    {
        var primaryScreen = DisplayServer.GetPrimaryScreen();
        var usableRect = DisplayServer.ScreenGetUsableRect(primaryScreen);
        var anchorWorld = new IntPoint(
            usableRect.Position.X + (usableRect.Size.X / 2),
            usableRect.Position.Y + usableRect.Size.Y);

        var bounds = _layout.ComputeWindowBounds(anchorWorld);
        DisplayServer.WindowSetPosition(new Vector2I(bounds.X, bounds.Y));
    }
}
