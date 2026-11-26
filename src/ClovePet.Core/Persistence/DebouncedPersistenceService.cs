using ClovePet.Core.Domain;

namespace ClovePet.Core.Persistence;

/// <summary>
/// Coalesces rapid state mutations in memory and flushes them asynchronously to
/// <see cref="IPetPersistenceStore"/> off the Godot main thread after a configurable debounce window.
/// </summary>
public sealed class DebouncedPersistenceService : IAsyncDisposable
{
    public static readonly TimeSpan DefaultDebounceDelay = TimeSpan.FromMilliseconds(250);

    private readonly IPetPersistenceStore _store;
    private readonly TimeSpan _debounceDelay;
    private readonly object _stateLock = new();
    private readonly SemaphoreSlim _flushGate = new(1, 1);
    private readonly Timer _debounceTimer;

    private AppSettings? _pendingAppSettings;
    private Dictionary<string, string> _pendingSettings = new(StringComparer.Ordinal);
    private Dictionary<string, bool> _pendingSkillPermissions = new(StringComparer.Ordinal);
    private VitalityState? _pendingVitalityState;
    private int _completedFlushCount;
    private bool _disposed;

    public DebouncedPersistenceService(
        IPetPersistenceStore store,
        TimeSpan? debounceDelay = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        var delay = debounceDelay ?? DefaultDebounceDelay;
        if (delay < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(debounceDelay), "Debounce delay must be non-negative.");
        }

        _debounceDelay = delay;
        _debounceTimer = new Timer(OnDebounceTimerElapsed, null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    public int CompletedFlushCount => Volatile.Read(ref _completedFlushCount);

    public event Action<Exception>? FlushError;

    public void QueueAppSettings(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        lock (_stateLock)
        {
            ThrowIfDisposedLocked();
            _pendingAppSettings = settings;
            ScheduleDebounceLocked();
        }
    }

    public void QueueSetting(string key, string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(value);

        lock (_stateLock)
        {
            ThrowIfDisposedLocked();
            _pendingSettings[key] = value;
            ScheduleDebounceLocked();
        }
    }

    public void QueueSkillPermission(string skillId, bool enabled)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(skillId);

        lock (_stateLock)
        {
            ThrowIfDisposedLocked();
            _pendingSkillPermissions[skillId] = enabled;
            ScheduleDebounceLocked();
        }
    }

    public void QueueVitalityState(VitalityState state)
    {
        ArgumentNullException.ThrowIfNull(state);

        lock (_stateLock)
        {
            ThrowIfDisposedLocked();
            _pendingVitalityState = state;
            ScheduleDebounceLocked();
        }
    }

    public async Task FlushAsync(CancellationToken cancellationToken = default)
    {
        _debounceTimer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);

        await _flushGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            while (true)
            {
                AppSettings? appSettings;
                Dictionary<string, string>? settings;
                Dictionary<string, bool>? skillPermissions;
                VitalityState? vitalityState;

                lock (_stateLock)
                {
                    appSettings = _pendingAppSettings;
                    _pendingAppSettings = null;

                    settings = _pendingSettings.Count > 0 ? _pendingSettings : null;
                    if (settings is not null)
                    {
                        _pendingSettings = new Dictionary<string, string>(StringComparer.Ordinal);
                    }

                    skillPermissions = _pendingSkillPermissions.Count > 0 ? _pendingSkillPermissions : null;
                    if (skillPermissions is not null)
                    {
                        _pendingSkillPermissions = new Dictionary<string, bool>(StringComparer.Ordinal);
                    }

                    vitalityState = _pendingVitalityState;
                    _pendingVitalityState = null;
                }

                if (appSettings is null && settings is null && skillPermissions is null && vitalityState is null)
                {
                    break;
                }

                if (appSettings is not null)
                {
                    await _store.SaveAppSettingsAsync(appSettings, cancellationToken).ConfigureAwait(false);
                }

                if (settings is not null)
                {
                    foreach (var (key, value) in settings)
                    {
                        await _store.SetSettingAsync(key, value, cancellationToken).ConfigureAwait(false);
                    }
                }

                if (skillPermissions is not null)
                {
                    foreach (var (skillId, enabled) in skillPermissions)
                    {
                        await _store.SetSkillPermissionAsync(skillId, enabled, cancellationToken).ConfigureAwait(false);
                    }
                }

                if (vitalityState is not null)
                {
                    await _store.SaveVitalityStateAsync(vitalityState, cancellationToken).ConfigureAwait(false);
                }

                Interlocked.Increment(ref _completedFlushCount);
            }
        }
        finally
        {
            _flushGate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        lock (_stateLock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
        }

        await _debounceTimer.DisposeAsync().ConfigureAwait(false);
        await FlushAsync().ConfigureAwait(false);
        _flushGate.Dispose();
    }

    private void ScheduleDebounceLocked()
    {
        _debounceTimer.Change(_debounceDelay, Timeout.InfiniteTimeSpan);
    }

    private void ThrowIfDisposedLocked()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
    }

    private void OnDebounceTimerElapsed(object? state)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                await FlushAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                FlushError?.Invoke(ex);
            }
        });
    }
}
