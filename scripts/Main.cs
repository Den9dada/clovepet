using System;
using System.Collections.Generic;
using System.Diagnostics;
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
using ClovePet.Core.Platform;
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
    private double _trayStatsRefreshAccumulator;
    private TimeSpan _lastCpuTotalTime = GetInitialCpuTime();
    private double _lastCpuSampleWallSeconds;
    private double _lastSampledCpuPercent;
    private PowerTier? _lastDisplayedPowerTier;
    private bool _pendingSleepStatsRefresh;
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

                    DispatchAvatarIntentIfChanged(_brainCoordinator?.CurrentAvatarIntent ?? _locomotionEngine.CurrentAvatarIntent);
                }
            }
            else
            {
                _snapshotService.AttachedWindowHandle = null;
                if (GetWindow().Visible && _shellHost is not null && _locomotionEngine is not null)
                {
                    var sleepIntent = _brainCoordinator?.CurrentAvatarIntent
                        ?? new AvatarIntent(AvatarPose.Sleep, _locomotionEngine.Facing, AvatarExpression.Sleepy);
                    DispatchAvatarIntentIfChanged(sleepIntent);
                }
            }

            _powerGovernor?.Update(ResolveEffectiveActivityState(), _snapshotService.CurrentSnapshot);

            var currentTier = _powerGovernor?.CurrentTier ?? PowerTier.Idle;
            _trayStatsRefreshAccumulator += delta;
            var tierChanged = _lastDisplayedPowerTier != currentTier;
            if (tierChanged)
            {
                _trayStatsRefreshAccumulator = 0;
                _lastDisplayedPowerTier = currentTier;
                _pendingSleepStatsRefresh = currentTier == PowerTier.Sleep;
                RefreshTrayStatusOnly();
            }
            else if (_pendingSleepStatsRefresh && _trayStatsRefreshAccumulator >= 1.5)
            {
                _pendingSleepStatsRefresh = false;
                _trayStatsRefreshAccumulator = 0;
                RefreshTrayStatusOnly();
            }
            else if (currentTier != PowerTier.Sleep && _trayStatsRefreshAccumulator >= 3.0)
            {
                _trayStatsRefreshAccumulator = 0;
                RefreshTrayStatusOnly();
            }
        }

        if (_shellHost is null || _nativeWindowHandle == 0 || !GetWindow().Visible)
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

        SetClickThrough(!_shellHost.IsPointOnPet(cursorScreenPos));
    }

    private void DispatchAvatarIntentIfChanged(AvatarIntent nextIntent)
    {
        if (_shellHost is null || _lastDispatchedIntent == nextIntent)
        {
            return;
        }

        _lastDispatchedIntent = nextIntent;
        _shellHost.DispatchIntent(nextIntent);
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

    private void SetClickThrough(bool shouldClickThrough)
    {
        if (_lastClickThroughState == shouldClickThrough || _desktopPlatform is null)
        {
            return;
        }

        _lastClickThroughState = shouldClickThrough;
        _desktopPlatform.SetPetWindowClickThrough(shouldClickThrough);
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
        _trayController.PixelScaleSelected += scale => _runtime?.SetPixelScale(scale);
        _trayController.SkillPermissionToggled += (skillId, enabled) => _runtime?.SetSkillPermission(skillId, enabled);
        _trayController.MenuAboutToPopup += RefreshTrayLiveStats;
        _trayController.ExitRequested += RequestCleanExit;
        AddChild(_trayController);
    }

    private void InitializePersistenceAndIpc()
    {
        _shutdownCts = new CancellationTokenSource();
        _persistenceStore = SqlitePersistenceStore.CreateDefault();
        _runtime = new PetRuntimeController(_persistenceStore);
        _runtime.StateChanged += () => RunOnMainThread(RefreshTrayState);
        _runtime.PetVisibilityChanged += visible => RunOnMainThread(() => ApplyPetVisibility(visible));
        _runtime.PixelScaleChanged += scale => RunOnMainThread(() => ApplyPixelScale(scale));
        _runtime.WakeRequested += () => RunOnMainThread(BringPetToForeground);
        _runtime.SkillTriggerRequested += payload => RunOnMainThread(() => OnSkillTriggerRequested(payload));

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

    private static void RunOnMainThread(Action action)
    {
        if (OS.GetThreadCallerId() == OS.GetMainThreadId())
        {
            action();
            return;
        }

        Callable.From(action).CallDeferred();
    }

    private void RefreshTrayState()
    {
        if (_runtime is null || _trayController is null)
        {
            return;
        }

        UpdatePowerTier();
        var summary = BuildLiveStatusSummary();
        _trayController.UpdateState(
            _runtime.IsPetVisible,
            _runtime.AutonomyMode,
            _runtime.PixelScale,
            summary);
        _trayController.UpdateSkills(BuildTraySkillItems());
    }

    private void RefreshTrayStatusOnly()
    {
        if (_runtime is null || _trayController is null)
        {
            return;
        }

        _trayController.UpdateStatusText(BuildLiveStatusSummary());
    }

    private void RefreshTrayLiveStats()
    {
        if (_runtime is null || _trayController is null)
        {
            return;
        }

        _trayController.UpdateStatusText(BuildLiveStatusSummary());
        _trayController.UpdateSkills(BuildTraySkillItems());
    }

    private static TimeSpan GetInitialCpuTime()
    {
        using var process = Process.GetCurrentProcess();
        return process.TotalProcessorTime;
    }

    private string BuildLiveStatusSummary()
    {
        var powerTier = _powerGovernor?.CurrentTier ?? PowerTier.Idle;
        var fps = Engine.GetFramesPerSecond();
        using var process = Process.GetCurrentProcess();
        var privateMemoryMb = process.PrivateMemorySize64 / (1024.0 * 1024.0);
        var cpuPercent = SampleCpuPercent(process);
        _lastDisplayedPowerTier = powerTier;
        return _runtime!.GetStatusSummary(powerTier, fps, privateMemoryMb, cpuPercent);
    }

    private double SampleCpuPercent(Process process)
    {
        var wallDelta = _elapsedSeconds - _lastCpuSampleWallSeconds;
        if (wallDelta >= 0.5)
        {
            var currentCpu = process.TotalProcessorTime;
            var cpuDeltaSeconds = (currentCpu - _lastCpuTotalTime).TotalSeconds;
            var cores = Math.Max(1, System.Environment.ProcessorCount);
            _lastSampledCpuPercent = Math.Clamp((cpuDeltaSeconds / (wallDelta * cores)) * 100.0, 0.0, 100.0);
            _lastCpuTotalTime = currentCpu;
            _lastCpuSampleWallSeconds = _elapsedSeconds;
        }

        return _lastSampledCpuPercent;
    }

    private IReadOnlyList<TraySkillItem> BuildTraySkillItems()
    {
        var items = new List<TraySkillItem>();
        var seenIds = new HashSet<string>(StringComparer.Ordinal);

        if (_skillRegistry is not null)
        {
            foreach (var descriptor in _skillRegistry.GetAllSkills())
            {
                seenIds.Add(descriptor.Id);
                items.Add(new TraySkillItem(
                    descriptor.Id,
                    descriptor.DisplayName,
                    _skillRegistry.IsSkillEnabled(descriptor.Id)));
            }
        }

        if (_runtime is not null)
        {
            foreach (var (skillId, enabled) in _runtime.GetSkillPermissionsSnapshot())
            {
                if (seenIds.Add(skillId))
                {
                    items.Add(new TraySkillItem(skillId, skillId, enabled));
                }
            }
        }

        items.Sort(static (a, b) => string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase));
        return items;
    }

    private void ApplyPetVisibility(bool isVisible)
    {
        var window = GetWindow();
        window.Visible = isVisible;
        if (isVisible)
        {
            BringPetToForeground();
        }
        else if (_snapshotService is not null)
        {
            _snapshotService.AttachedWindowHandle = null;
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
        if (_shellHost is null)
        {
            return;
        }

        _shellHost.SetPixelScale(pixelScale);
        _layout = _shellHost.Layout;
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
