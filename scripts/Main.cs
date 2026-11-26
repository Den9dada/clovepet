using System;
using System.Threading.Tasks;
using ClovePet.Avatar;
using ClovePet.Core.Avatar;
using ClovePet.Core.Domain;
using ClovePet.Core.Geometry;
using ClovePet.Core.Ipc;
using ClovePet.Core.Lifecycle;
using ClovePet.Core.Persistence;
using ClovePet.Core.Shell;
using ClovePet.Core.Windowing;
using ClovePet.Platform.Win32;
using ClovePet.UI;
using Godot;

namespace ClovePet;

/// <summary>
/// Godot 4.7 shell entry point: enforces single-instance execution with Named Pipe wake handoff,
/// initializes embedded SQLite persistence in WAL mode, wires the Windows system tray,
/// configures the tight-fit borderless transparent tool window, and updates per-pixel click-through.
/// </summary>
public partial class Main : Node2D
{
    private NamedMutexSingleInstanceGuard? _singleInstanceGuard;
    private SqlitePersistenceStore? _persistenceStore;
    private PetRuntimeController? _runtime;
    private NamedPipeIpcServer? _ipcServer;
    private SystemTrayController? _trayController;
    private PixelArtAvatarAdapter? _avatar;
    private TightFitWindowLayout _layout = new(
        TightFitWindowLayout.DefaultLogicalCanvasSize,
        TightFitWindowLayout.DefaultBottomCenterAnchor,
        pixelScale: 1);
    private nint _nativeWindowHandle;
    private bool? _lastClickThroughState;
    private bool _shuttingDown;

    public override void _Ready()
    {
        _singleInstanceGuard = new NamedMutexSingleInstanceGuard();
        if (!_singleInstanceGuard.IsPrimaryInstance)
        {
            GD.Print("ClovePet is already running; sending Wake IPC and exiting duplicate instance cleanly.");
            TrySendWakeToPrimaryInstance();
            GetTree().Quit(0);
            return;
        }

        ConfigureTightFitWindow();

        _avatar = GetNode<PixelArtAvatarAdapter>("PixelArtAvatar");
        _avatar.ApplyIntent(new AvatarIntent(AvatarPose.Idle, AvatarFacing.Right, AvatarExpression.Neutral));

        PositionOnPrimaryWorkArea();

        InitializeSystemTray();
        InitializePersistenceAndIpc();
    }

    public override void _Process(double delta)
    {
        if (_avatar is null || _nativeWindowHandle == 0 || !GetWindow().Visible)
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

    public override void _Notification(int what)
    {
        if (what == NotificationWMCloseRequest)
        {
            RequestCleanExit();
        }
    }

    public override void _ExitTree()
    {
        ShutdownServicesSynchronously();
        _singleInstanceGuard?.Dispose();
        _singleInstanceGuard = null;
    }

    private void InitializeSystemTray()
    {
        _trayController = new SystemTrayController
        {
            Name = "SystemTrayController"
        };
        _trayController.ToggleVisibilityRequested += () => _runtime?.TogglePetVisibility();
        _trayController.AutonomyModeSelected += mode => _runtime?.SetAutonomyMode(mode);
        _trayController.ExitRequested += RequestCleanExit;
        AddChild(_trayController);
    }

    private void InitializePersistenceAndIpc()
    {
        _persistenceStore = SqlitePersistenceStore.CreateDefault();
        _runtime = new PetRuntimeController(_persistenceStore);
        _runtime.StateChanged += RefreshTrayState;
        _runtime.PetVisibilityChanged += ApplyPetVisibility;
        _runtime.PixelScaleChanged += ApplyPixelScale;
        _runtime.WakeRequested += BringPetToForeground;
        _runtime.SkillTriggerRequested += OnSkillTriggerRequested;

        _ipcServer = new NamedPipeIpcServer(IpcProtocolConstants.DefaultPipeName);
        _ipcServer.MessageReceived += message =>
        {
            // Marshal IPC callbacks onto the Godot main thread.
            Callable.From(() => _runtime?.HandleIpcMessage(message)).CallDeferred();
        };
        _ipcServer.ListenerError += ex => GD.PushWarning($"ClovePet IPC listener warning: {ex.Message}");
        _ipcServer.Start();

        _ = Task.Run(async () =>
        {
            try
            {
                await _persistenceStore.InitializeAsync().ConfigureAwait(false);
                await _runtime.InitializeAsync().ConfigureAwait(false);

                Callable.From(() =>
                {
                    if (_runtime is null)
                    {
                        return;
                    }

                    ApplyPixelScale(_runtime.PixelScale);
                    RefreshTrayState();
                }).CallDeferred();
            }
            catch (Exception ex)
            {
                GD.PushError($"ClovePet persistence initialization failed: {ex.Message}");
            }
        });
    }

    private void RefreshTrayState()
    {
        if (_runtime is null || _trayController is null)
        {
            return;
        }

        _trayController.UpdateState(_runtime.IsPetVisible, _runtime.AutonomyMode, _runtime.GetStatusSummary());
    }

    private void ApplyPetVisibility(bool isVisible)
    {
        var window = GetWindow();
        window.Visible = isVisible;
        if (isVisible)
        {
            BringPetToForeground();
        }
    }

    private void BringPetToForeground()
    {
        var window = GetWindow();
        if (!window.Visible)
        {
            window.Visible = true;
        }

        DisplayServer.WindowMoveToForeground();
    }

    private void ApplyPixelScale(int pixelScale)
    {
        if (_avatar is null)
        {
            return;
        }

        _layout = _layout.WithPixelScale(pixelScale);
        _avatar.PixelScale = pixelScale;
        DisplayServer.WindowSetSize(new Vector2I(_layout.WindowSize.Width, _layout.WindowSize.Height));
        PositionOnPrimaryWorkArea();
    }

    private void OnSkillTriggerRequested(SkillTriggerPayload payload)
    {
        GD.Print($"ClovePet received SkillTrigger IPC: {payload.SkillId} ({payload.FilePaths.Count} file(s)).");
        BringPetToForeground();
    }

    private void RequestCleanExit()
    {
        if (_shuttingDown)
        {
            return;
        }

        _shuttingDown = true;
        ShutdownServicesSynchronously();
        GetTree().Quit(0);
    }

    private void ShutdownServicesSynchronously()
    {
        var ipcServer = _ipcServer;
        _ipcServer = null;

        var runtime = _runtime;
        _runtime = null;

        var store = _persistenceStore;
        _persistenceStore = null;

        if (ipcServer is null && runtime is null && store is null)
        {
            return;
        }

        try
        {
            Task.Run(async () =>
            {
                if (ipcServer is not null)
                {
                    await ipcServer.DisposeAsync().ConfigureAwait(false);
                }

                if (runtime is not null)
                {
                    await runtime.DisposeAsync().ConfigureAwait(false);
                }

                if (store is not null)
                {
                    await store.DisposeAsync().ConfigureAwait(false);
                }
            }).Wait(TimeSpan.FromSeconds(3));
        }
        catch (Exception ex)
        {
            GD.PushWarning($"ClovePet shutdown warning: {ex.Message}");
        }
    }

    private static void TrySendWakeToPrimaryInstance()
    {
        try
        {
            var client = new NamedPipeIpcClient(IpcProtocolConstants.DefaultPipeName);
            Task.Run(() => client.SendWakeAsync(TimeSpan.FromMilliseconds(500))).Wait(TimeSpan.FromSeconds(1));
        }
        catch (Exception)
        {
            // Best-effort wake handoff.
        }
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
