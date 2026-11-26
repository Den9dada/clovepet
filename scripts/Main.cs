using ClovePet.Avatar;
using ClovePet.Core.Avatar;
using ClovePet.Core.Geometry;
using ClovePet.Core.Lifecycle;
using ClovePet.Core.Windowing;
using ClovePet.Platform.Win32;
using Godot;

namespace ClovePet;

/// <summary>
/// Godot 4.7 shell entry point: enforces single-instance execution, configures the tight-fit
/// borderless transparent tool window, anchors the PixelArtAvatarAdapter, and updates per-pixel
/// mouse click-through.
/// </summary>
public partial class Main : Node2D
{
    private NamedMutexSingleInstanceGuard? _singleInstanceGuard;
    private PixelArtAvatarAdapter? _avatar;
    private TightFitWindowLayout _layout = new(
        TightFitWindowLayout.DefaultLogicalCanvasSize,
        TightFitWindowLayout.DefaultBottomCenterAnchor,
        pixelScale: 1);
    private nint _nativeWindowHandle;
    private bool? _lastClickThroughState;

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

        _avatar = GetNode<PixelArtAvatarAdapter>("PixelArtAvatar");
        _avatar.ApplyIntent(new AvatarIntent(AvatarPose.Idle, AvatarFacing.Right, AvatarExpression.Neutral));

        PositionOnPrimaryWorkArea();
    }

    public override void _Process(double delta)
    {
        if (_avatar is null || _nativeWindowHandle == 0)
        {
            return;
        }

        if (!Win32WindowStyles.TryGetCursorScreenPosition(out var cursorScreenPos))
        {
            return;
        }

        var windowPos = DisplayServer.WindowGetPosition();
        var windowSize = DisplayServer.WindowGetSize();
        var windowBounds = new IntRect(windowPos.X, windowPos.Y, windowSize.X, windowSize.Y);

        var localPoint = _layout.ScreenToLogicalCanvas(windowBounds, cursorScreenPos);
        var isOpaque = localPoint is not null && _avatar.IsPointOpaque(localPoint.Value);
        var shouldClickThrough = !isOpaque;

        if (_lastClickThroughState != shouldClickThrough)
        {
            _lastClickThroughState = shouldClickThrough;
            Win32WindowStyles.SetClickThrough(_nativeWindowHandle, shouldClickThrough);
        }
    }

    public override void _ExitTree()
    {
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
