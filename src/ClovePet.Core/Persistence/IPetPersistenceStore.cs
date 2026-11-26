using ClovePet.Core.Domain;

namespace ClovePet.Core.Persistence;

/// <summary>
/// Async persistence boundary for user settings, Skill permission toggles, and Vitality State.
/// </summary>
public interface IPetPersistenceStore : IAsyncDisposable
{
    Task InitializeAsync(CancellationToken cancellationToken = default);

    Task<string?> GetSettingAsync(string key, CancellationToken cancellationToken = default);

    Task SetSettingAsync(string key, string value, CancellationToken cancellationToken = default);

    Task<AppSettings> GetAppSettingsAsync(CancellationToken cancellationToken = default);

    Task SaveAppSettingsAsync(AppSettings settings, CancellationToken cancellationToken = default);

    Task<bool> GetSkillPermissionAsync(string skillId, bool defaultValue = false, CancellationToken cancellationToken = default);

    Task SetSkillPermissionAsync(string skillId, bool enabled, CancellationToken cancellationToken = default);

    Task<IReadOnlyDictionary<string, bool>> GetAllSkillPermissionsAsync(CancellationToken cancellationToken = default);

    Task<VitalityState> GetVitalityStateAsync(CancellationToken cancellationToken = default);

    Task SaveVitalityStateAsync(VitalityState state, CancellationToken cancellationToken = default);
}
