using System;
using System.Threading;
using System.Threading.Tasks;
using ClovePet.Avatar;
using ClovePet.Core.Avatar;
using ClovePet.Core.Brain;
using ClovePet.Core.Domain;
using ClovePet.Core.Geometry;
using ClovePet.Core.Ipc;
using ClovePet.Core.Lifecycle;
using ClovePet.Core.Locomotion;
using ClovePet.Core.Perception;
using ClovePet.Core.Persistence;
using ClovePet.Core.Power;
using ClovePet.Core.Shell;
using ClovePet.Core.Skills;
using ClovePet.Core.Windowing;
using ClovePet.Platform.Win32;
using ClovePet.UI;
using Godot;

namespace ClovePet;

/// <summary>
/// Godot 4.7 shell entry point: enforces single-instance execution with Named Pipe wake handoff,
/// initializes embedded SQLite persistence in WAL mode, wires the Windows system tray,
/// Win32 event-driven desktop perception, and three-tier dynamic power governance,
/// configures the tight-fit borderless transparent tool window, and updates per-pixel click-through.
/// </summary>
public partial class Main : Node2D
{
    private NamedMutexSingleInstanceGuard? _singleInstanceGuard;
    private SqlitePersistenceStore? _persistenceStore;
    private PetRuntimeController? _runtime;
    private NamedPipeIpcServer? _ipcServer;
    private SystemTrayController? _trayController;
    private Win32DesktopPlatform? _desktopPlatform;
    private DesktopSnapshotService? _snapshotService;
    private PowerGovernor? _powerGovernor;
    private PetShellHost? _shellHost;
    private PetLocomotionEngine? _locomotionEngine;
    private SkillRegistry? _skillRegistry;
    private IPetBrain? _petBrain;
    private PetBrainCoordinator? _brainCoordinator;
    private CancellationTokenSource? _shutdownCts;
    private PixelArtAvatarAdapter? _avatar;
    private TightFitWindowLayout _layout = new(
        TightFitWindowLayout.DefaultLogicalCanvasSize,
        TightFitWindowLayout.DefaultBottomCenterAnchor,
        pixelScale: 1);
    private nint _nativeWindowHandle;
    private bool? _lastClickThroughState;
    private AvatarIntent? _lastDispatchedIntent;
    private double _elapsedSeconds;
    private bool _isMouseGrabbing;
    private bool _isBrainTickRunning;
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

        _desktopPlatform = new Win32DesktopPlatform(_nativeWindowHandle);
        _avatar = GetNode<PixelArtAvatarAdapter>("PixelArtAvatar");
        _shellHost = new PetShellHost(_desktopPlatform, _avatar, _singleInstanceGuard, _layout);
        _shellHost.TryStart();

        _snapshotService = new DesktopSnapshotService(_desktopPlatform);
        _powerGovernor = new PowerGovernor(_desktopPlatform);
        _locomotionEngine = new PetLocomotionEngine(_shellHost.CurrentAnchorWorldPosition);
        _lastDispatchedIntent = _locomotionEngine.CurrentAvatarIntent;
        _powerGovernor.Update(ResolveEffectiveActivityState(), _snapshotService.CurrentSnapshot);

        InitializeSystemTray();
        InitializePersistenceAndIpc();
    }

    public override void _Input(InputEvent @event)
    {
        if (_shellHost is null || _locomotionEngine is null || !GetWindow().Visible)
        {
            return;
        }

        if (@event is InputEventMouseButton { ButtonIndex: MouseButton.Left } mouseButton)
        {
            if (mouseButton.Pressed)
            {
                if (TryGetCursorScreenPosition(out var cursorScreenPos)
                    && _shellHost.IsPointOnPet(cursorScreenPos))
                {
                    _isMouseGrabbing = true;
                    _locomotionEngine.BeginGrab(cursorScreenPos, _elapsedSeconds);
                    SetClickThrough(false);
                }
            }
            else if (_isMouseGrabbing)
            {
                _isMouseGrabbing = false;
                _locomotionEngine.ReleaseGrab(_elapsedSeconds);
            }
        }
        else if (@event is InputEventMouseMotion && _isMouseGrabbing)
        {
            if (TryGetCursorScreenPosition(out var cursorScreenPos))
            {
                _locomotionEngine.UpdateGrab(cursorScreenPos, _elapsedSeconds);
            }
        }
    }

    public override void _Process(double delta)
    {
        _elapsedSeconds += delta;
        _desktopPlatform?.PumpEvents(delta);

        if (_isMouseGrabbing && _locomotionEngine is not null)
        {
            if (!Input.IsMouseButtonPressed(MouseButton.Left))
            {
                _isMouseGrabbing = false;
                _locomotionEngine.ReleaseGrab(_elapsedSeconds);
            }
            else if (TryGetCursorScreenPosition(out var grabbedCursorPos))
            {
                _locomotionEngine.UpdateGrab(grabbedCursorPos, _elapsedSeconds);
            }
        }

        if (_snapshotService is not null)
        {
            var elapsed = TimeSpan.FromSeconds(delta);
            _snapshotService.Tick(elapsed);

            if (_brainCoordinator is not null && !_isBrainTickRunning && !_isMouseGrabbing)
            {
                StepBrainCoordinator(elapsed);
            }

            if (_locomotionEngine is not null
                && GetWindow().Visible
                && (_isMouseGrabbing || _runtime is not { AutonomyMode: AutonomyMode.Focus }))
            {
                _locomotionEngine.Step(delta, _snapshotService.CurrentSnapshot);
                _snapshotService.AttachedWindowHandle = _locomotionEngine.AttachedWindowHandle != 0
                    ? _locomotionEngine.AttachedWindowHandle
                    : null;

                if (_shellHost is not null)
                {
                    if (_shellHost.CurrentAnchorWorldPosition != _locomotionEngine.AnchorPosition)
                    {
                        _shellHost.MoveAnchorTo(_locomotionEngine.AnchorPosition);
                    }

                    var nextIntent = _locomotionEngine.CurrentAvatarIntent;
                    if (_lastDispatchedIntent != nextIntent)
                    {
                        _lastDispatchedIntent = nextIntent;
                        _shellHost.DispatchIntent(nextIntent);
                    }
                }
            }

            _powerGovernor?.Update(ResolveEffectiveActivityState(), _snapshotService.CurrentSnapshot);
        }

        if (_avatar is null || _nativeWindowHandle == 0 || !GetWindow().Visible)
        {
            return;
        }

        if (_isMouseGrabbing)
        {
            SetClickThrough(false);
            return;
        }

        if (!TryGetCursorScreenPosition(out var cursorScreenPos))
        {
            return;
        }

        var isOpaque = _shellHost is not null
            ? _shellHost.IsPointOnPet(cursorScreenPos)
            : IsCursorOnAvatarFallback(cursorScreenPos);
        SetClickThrough(!isOpaque);
    }

    private bool TryGetCursorScreenPosition(out IntPoint cursorScreenPos)
    {
        if (Win32WindowStyles.TryGetCursorScreenPosition(out cursorScreenPos))
        {
            return true;
        }

        var mousePos = DisplayServer.MouseGetPosition();
        cursorScreenPos = new IntPoint(mousePos.X, mousePos.Y);
        return true;
    }

    private bool IsCursorOnAvatarFallback(IntPoint cursorScreenPos)
    {
        if (_avatar is null)
        {
            return false;
        }

        var windowBounds = _desktopPlatform?.GetPetWindowBounds()
            ?? new IntRect(
                DisplayServer.WindowGetPosition().X,
                DisplayServer.WindowGetPosition().Y,
                DisplayServer.WindowGetSize().X,
                DisplayServer.WindowGetSize().Y);

        var activeLayout = _shellHost?.Layout ?? _layout;
        var localPoint = activeLayout.ScreenToLogicalCanvas(windowBounds, cursorScreenPos);
        return localPoint is not null && _avatar.IsPointOpaque(localPoint.Value);
    }

    private void SetClickThrough(bool shouldClickThrough)
    {
        if (_lastClickThroughState == shouldClickThrough)
        {
            return;
        }

        _lastClickThroughState = shouldClickThrough;
        if (_desktopPlatform is not null)
        {
            _desktopPlatform.SetPetWindowClickThrough(shouldClickThrough);
        }
        else if (_nativeWindowHandle != 0)
        {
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
        _shutdownCts = new CancellationTokenSource();
        _persistenceStore = SqlitePersistenceStore.CreateDefault();
        _runtime = new PetRuntimeController(_persistenceStore);
        _runtime.StateChanged += RefreshTrayState;
        _runtime.PetVisibilityChanged += ApplyPetVisibility;
        _runtime.PixelScaleChanged += ApplyPixelScale;
        _runtime.WakeRequested += BringPetToForeground;
        _runtime.SkillTriggerRequested += OnSkillTriggerRequested;

        _skillRegistry = new SkillRegistry(_runtime);
        _petBrain = new RoamingPetBrain();
        if (_locomotionEngine is not null && _snapshotService is not null && _powerGovernor is not null)
        {
            _brainCoordinator = new PetBrainCoordinator(
                _petBrain,
                _locomotionEngine,
                _snapshotService,
                _runtime,
                _powerGovernor,
                _skillRegistry);
            _brainCoordinator.Spoke += utterance => GD.Print($"ClovePet: {utterance}");
        }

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
        UpdatePowerTier();
    }

    private void ApplyPetVisibility(bool isVisible)
    {
        var window = GetWindow();
        window.Visible = isVisible;
        if (isVisible)
        {
            BringPetToForeground();
        }

        UpdatePowerTier();
    }

    private void UpdatePowerTier()
    {
        if (_snapshotService is not null)
        {
            _powerGovernor?.Update(ResolveEffectiveActivityState(), _snapshotService.CurrentSnapshot);
        }
    }

    private PetActivityState ResolveEffectiveActivityState()
    {
        if (!GetWindow().Visible || _runtime is { IsPetVisible: false } or { AutonomyMode: AutonomyMode.Focus })
        {
            return PetActivityState.Sleeping;
        }

        if (_brainCoordinator is not null)
        {
            return _brainCoordinator.EffectiveActivityState;
        }

        return _locomotionEngine?.ActivityState ?? PetActivityState.Idle;
    }

    private void StepBrainCoordinator(TimeSpan elapsed)
    {
        var coordinator = _brainCoordinator;
        if (coordinator is null)
        {
            return;
        }

        var ct = _shutdownCts?.Token ?? CancellationToken.None;
        var tickTask = coordinator.TickAsync(elapsed, ct);
        if (tickTask.IsCompleted)
        {
            // Fast path: zero allocations when Brain/coordinator completes synchronously.
            if (tickTask.IsFaulted)
            {
                try
                {
                    tickTask.GetAwaiter().GetResult();
                }
                catch (OperationCanceledException)
                {
                    // Expected during shutdown.
                }
                catch (Exception ex)
                {
                    GD.PushWarning($"ClovePet brain tick warning: {ex.Message}");
                }
            }

            return;
        }

        _isBrainTickRunning = true;
        _ = CompleteBrainTickAsync(tickTask);
    }

    private async Task CompleteBrainTickAsync(ValueTask tickTask)
    {
        try
        {
            await tickTask;
        }
        catch (OperationCanceledException)
        {
            // Expected during shutdown.
        }
        catch (Exception ex)
        {
            GD.PushWarning($"ClovePet async brain tick warning: {ex.Message}");
        }
        finally
        {
            _isBrainTickRunning = false;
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
        if (_shellHost is not null)
        {
            _shellHost.SetPixelScale(pixelScale);
            _layout = _shellHost.Layout;
            return;
        }

        if (_avatar is null)
        {
            return;
        }

        _layout = _layout.WithPixelScale(pixelScale);
        _avatar.PixelScale = pixelScale;
        DisplayServer.WindowSetSize(new Vector2I(_layout.WindowSize.Width, _layout.WindowSize.Height));
    }

    private void OnSkillTriggerRequested(SkillTriggerPayload payload)
    {
        GD.Print($"ClovePet received SkillTrigger IPC: {payload.SkillId} ({payload.FilePaths.Count} file(s)).");
        BringPetToForeground();

        if (_skillRegistry is null)
        {
            return;
        }

        var context = SkillExecutionContext.ForUserTrigger(
            SkillTriggerSource.ContextMenu,
            filePaths: payload.FilePaths,
            triggerScreenPos: payload.TriggerScreenPos,
            cancellationToken: _shutdownCts?.Token ?? CancellationToken.None);

        _ = ExecuteSkillTriggerAsync(payload.SkillId, context);
    }

    private async Task ExecuteSkillTriggerAsync(string skillId, SkillExecutionContext context)
    {
        if (_skillRegistry is null)
        {
            return;
        }

        try
        {
            var result = await _skillRegistry.ExecuteAsync(skillId, context).ConfigureAwait(false);
            if (!result.IsSuccess)
            {
                GD.PushWarning($"ClovePet Skill '{skillId}' did not execute ({result.Status}): {result.Message}");
            }
        }
        catch (Exception ex)
        {
            GD.PushWarning($"ClovePet Skill '{skillId}' dispatch error: {ex.Message}");
        }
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
        _shutdownCts?.Cancel();
        _shutdownCts?.Dispose();
        _shutdownCts = null;

        _brainCoordinator = null;
        _petBrain = null;
        _skillRegistry = null;

        _snapshotService?.Dispose();
        _snapshotService = null;

        _shellHost?.Dispose();
        _shellHost = null;

        _desktopPlatform?.Dispose();
        _desktopPlatform = null;

        _locomotionEngine = null;
        _powerGovernor = null;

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
}
