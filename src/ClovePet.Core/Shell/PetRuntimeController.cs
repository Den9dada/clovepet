using System.Globalization;
using ClovePet.Core.Domain;
using ClovePet.Core.Ipc;
using ClovePet.Core.Persistence;
using ClovePet.Core.Platform;

namespace ClovePet.Core.Shell;

/// <summary>
/// Coordinates persisted user settings, Autonomy Mode, Skill permission flags, Vitality State,
/// Pet visibility, and incoming IPC commands for the tray and shell host.
/// </summary>
public sealed class PetRuntimeController : IAsyncDisposable
{
    private readonly IPetPersistenceStore _store;
    private readonly DebouncedPersistenceService _persistence;
    private readonly Dictionary<string, bool> _skillPermissions = new(StringComparer.Ordinal);
    private bool _disposed;

    public PetRuntimeController(
        IPetPersistenceStore store,
        TimeSpan? debounceDelay = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _persistence = new DebouncedPersistenceService(store, debounceDelay);
    }

    public AutonomyMode AutonomyMode { get; private set; } = AppSettings.Default.AutonomyMode;

    public int PixelScale { get; private set; } = AppSettings.Default.PixelScale;

    public bool IsPetVisible { get; private set; } = true;

    public VitalityState Vitality { get; private set; } = VitalityState.Default();

    public event Action? StateChanged;

    public event Action<bool>? PetVisibilityChanged;

    public event Action<AutonomyMode>? AutonomyModeChanged;

    public event Action<int>? PixelScaleChanged;

    public event Action? WakeRequested;

    public event Action<SkillTriggerPayload>? SkillTriggerRequested;

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        var settings = await _store.GetAppSettingsAsync(cancellationToken).ConfigureAwait(false);
        var permissions = await _store.GetAllSkillPermissionsAsync(cancellationToken).ConfigureAwait(false);
        var vitality = await _store.GetVitalityStateAsync(cancellationToken).ConfigureAwait(false);

        AutonomyMode = settings.AutonomyMode;
        PixelScale = AppSettings.ClampPixelScale(settings.PixelScale);
        Vitality = vitality;

        _skillPermissions.Clear();
        foreach (var (skillId, enabled) in permissions)
        {
            _skillPermissions[skillId] = enabled;
        }

        StateChanged?.Invoke();
    }

    public void SetAutonomyMode(AutonomyMode mode)
    {
        if (AutonomyMode == mode)
        {
            return;
        }

        AutonomyMode = mode;
        _persistence.QueueAppSettings(new AppSettings(AutonomyMode, PixelScale));
        AutonomyModeChanged?.Invoke(mode);
        StateChanged?.Invoke();
    }

    public void SetPixelScale(int pixelScale)
    {
        var clamped = AppSettings.ClampPixelScale(pixelScale);
        if (PixelScale == clamped)
        {
            return;
        }

        PixelScale = clamped;
        _persistence.QueueAppSettings(new AppSettings(AutonomyMode, PixelScale));
        PixelScaleChanged?.Invoke(clamped);
        StateChanged?.Invoke();
    }

    public void SetPetVisible(bool isVisible)
    {
        if (IsPetVisible == isVisible)
        {
            return;
        }

        IsPetVisible = isVisible;
        PetVisibilityChanged?.Invoke(isVisible);
        StateChanged?.Invoke();
    }

    public void TogglePetVisibility() => SetPetVisible(!IsPetVisible);

    public bool IsSkillEnabled(string skillId, bool defaultValue = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(skillId);
        return _skillPermissions.TryGetValue(skillId, out var enabled) ? enabled : defaultValue;
    }

    public void SetSkillPermission(string skillId, bool enabled)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(skillId);
        _skillPermissions[skillId] = enabled;
        _persistence.QueueSkillPermission(skillId, enabled);
        StateChanged?.Invoke();
    }

    public IReadOnlyDictionary<string, bool> GetSkillPermissionsSnapshot() =>
        new Dictionary<string, bool>(_skillPermissions, StringComparer.Ordinal);

    public void UpdateVitality(VitalityState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        Vitality = VitalityState.Create(state.Energy, state.Hunger, state.Mood, state.UpdatedAtUtc);
        _persistence.QueueVitalityState(Vitality);
        StateChanged?.Invoke();
    }

    public void HandleIpcMessage(IpcMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);

        switch (message.Command)
        {
            case IpcCommandKind.Wake:
                SetPetVisible(true);
                WakeRequested?.Invoke();
                break;

            case IpcCommandKind.SkillTrigger:
                if (message.SkillTrigger is not null)
                {
                    SkillTriggerRequested?.Invoke(message.SkillTrigger);
                }
                break;
        }
    }

    public string GetStatusSummary()
    {
        var visibilityText = IsPetVisible ? "Visible" : "Hidden";
        return $"{visibilityText} | Mode: {AutonomyMode} | Scale: {PixelScale}x";
    }

    public string GetStatusSummary(
        PowerTier powerTier,
        double? fps = null,
        double? workingSetMb = null,
        double? cpuPercent = null)
    {
        var summary = $"{GetStatusSummary()} | Tier: {powerTier}";
        if (fps is { } currentFps)
        {
            summary += string.Create(CultureInfo.InvariantCulture, $" | {Math.Round(currentFps):0} FPS");
        }

        if (cpuPercent is { } cpu)
        {
            summary += string.Create(CultureInfo.InvariantCulture, $" | CPU {cpu:0.0}%");
        }

        if (workingSetMb is { } ramMb)
        {
            summary += string.Create(CultureInfo.InvariantCulture, $" | {ramMb:0.0} MB");
        }

        return summary;
    }

    public Task FlushAsync(CancellationToken cancellationToken = default) =>
        _persistence.FlushAsync(cancellationToken);

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        await _persistence.DisposeAsync().ConfigureAwait(false);
    }
}
