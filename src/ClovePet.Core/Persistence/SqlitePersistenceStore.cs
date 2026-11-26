using System.Globalization;
using ClovePet.Core.Domain;
using Microsoft.Data.Sqlite;

namespace ClovePet.Core.Persistence;

/// <summary>
/// Embedded SQLite persistence store running in WAL mode with async operations.
/// </summary>
public sealed class SqlitePersistenceStore : IPetPersistenceStore
{
    public const string AutonomyModeSettingKey = "AutonomyMode";
    public const string PixelScaleSettingKey = "PixelScale";

    private readonly string _connectionString;
    private readonly bool _isInMemory;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private SqliteConnection? _connection;
    private bool _disposed;

    public SqlitePersistenceStore(string connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new ArgumentException("Connection string must not be empty.", nameof(connectionString));
        }

        _connectionString = connectionString;
        _isInMemory = connectionString.Contains(":memory:", StringComparison.OrdinalIgnoreCase);
    }

    public static string GetDefaultDatabasePath()
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        return Path.Combine(appData, "ClovePet", "clovepet.db");
    }

    public static SqlitePersistenceStore CreateDefault() =>
        CreateFromFile(GetDefaultDatabasePath());

    public static SqlitePersistenceStore CreateInMemory() =>
        new("Data Source=:memory:");

    public static SqlitePersistenceStore CreateFromFile(string databasePath)
    {
        if (string.IsNullOrWhiteSpace(databasePath))
        {
            throw new ArgumentException("Database path must not be empty.", nameof(databasePath));
        }

        var fullPath = Path.GetFullPath(databasePath);
        var directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = fullPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false
        };

        return new SqlitePersistenceStore(builder.ToString());
    }

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var connection = await EnsureConnectionOpenLockedAsync(cancellationToken).ConfigureAwait(false);

            await using var pragmaCommand = connection.CreateCommand();
            pragmaCommand.CommandText =
                """
                PRAGMA journal_mode = WAL;
                PRAGMA synchronous = NORMAL;
                PRAGMA busy_timeout = 5000;
                """;
            await pragmaCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

            await using var schemaCommand = connection.CreateCommand();
            schemaCommand.CommandText =
                """
                CREATE TABLE IF NOT EXISTS app_settings (
                    key TEXT PRIMARY KEY,
                    value TEXT NOT NULL,
                    updated_at TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS skill_permissions (
                    skill_id TEXT PRIMARY KEY,
                    enabled INTEGER NOT NULL,
                    updated_at TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS vitality_state (
                    id INTEGER PRIMARY KEY CHECK (id = 1),
                    energy REAL NOT NULL,
                    hunger REAL NOT NULL,
                    mood REAL NOT NULL,
                    updated_at TEXT NOT NULL
                );
                """;
            await schemaCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<string> GetJournalModeAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var connection = await EnsureConnectionOpenLockedAsync(cancellationToken).ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA journal_mode;";
            var result = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
            return Convert.ToString(result, CultureInfo.InvariantCulture) ?? string.Empty;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<string?> GetSettingAsync(string key, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var connection = await EnsureConnectionOpenLockedAsync(cancellationToken).ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT value FROM app_settings WHERE key = $key;";
            command.Parameters.AddWithValue("$key", key);
            var result = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
            return result is null or DBNull ? null : Convert.ToString(result, CultureInfo.InvariantCulture);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SetSettingAsync(string key, string value, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(value);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var connection = await EnsureConnectionOpenLockedAsync(cancellationToken).ConfigureAwait(false);
            await UpsertSettingLockedAsync(connection, key, value, DateTimeOffset.UtcNow, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<AppSettings> GetAppSettingsAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var connection = await EnsureConnectionOpenLockedAsync(cancellationToken).ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT key, value FROM app_settings WHERE key IN ($autonomyKey, $scaleKey);";
            command.Parameters.AddWithValue("$autonomyKey", AutonomyModeSettingKey);
            command.Parameters.AddWithValue("$scaleKey", PixelScaleSettingKey);

            var autonomyMode = AppSettings.Default.AutonomyMode;
            var pixelScale = AppSettings.Default.PixelScale;

            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var key = reader.GetString(0);
                var value = reader.GetString(1);

                if (string.Equals(key, AutonomyModeSettingKey, StringComparison.Ordinal)
                    && Enum.TryParse<AutonomyMode>(value, ignoreCase: true, out var parsedMode))
                {
                    autonomyMode = parsedMode;
                }
                else if (string.Equals(key, PixelScaleSettingKey, StringComparison.Ordinal)
                    && int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedScale))
                {
                    pixelScale = AppSettings.ClampPixelScale(parsedScale);
                }
            }

            return new AppSettings(autonomyMode, pixelScale);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SaveAppSettingsAsync(AppSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var connection = await EnsureConnectionOpenLockedAsync(cancellationToken).ConfigureAwait(false);
            var now = DateTimeOffset.UtcNow;

            await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            await UpsertSettingLockedAsync(
                connection,
                AutonomyModeSettingKey,
                settings.AutonomyMode.ToString(),
                now,
                cancellationToken,
                transaction).ConfigureAwait(false);
            await UpsertSettingLockedAsync(
                connection,
                PixelScaleSettingKey,
                AppSettings.ClampPixelScale(settings.PixelScale).ToString(CultureInfo.InvariantCulture),
                now,
                cancellationToken,
                transaction).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<bool> GetSkillPermissionAsync(
        string skillId,
        bool defaultValue = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(skillId);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var connection = await EnsureConnectionOpenLockedAsync(cancellationToken).ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT enabled FROM skill_permissions WHERE skill_id = $skillId;";
            command.Parameters.AddWithValue("$skillId", skillId);
            var result = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
            if (result is null or DBNull)
            {
                return defaultValue;
            }

            return Convert.ToInt64(result, CultureInfo.InvariantCulture) != 0;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SetSkillPermissionAsync(
        string skillId,
        bool enabled,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(skillId);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var connection = await EnsureConnectionOpenLockedAsync(cancellationToken).ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            command.CommandText =
                """
                INSERT INTO skill_permissions (skill_id, enabled, updated_at)
                VALUES ($skillId, $enabled, $updatedAt)
                ON CONFLICT(skill_id) DO UPDATE SET
                    enabled = excluded.enabled,
                    updated_at = excluded.updated_at;
                """;
            command.Parameters.AddWithValue("$skillId", skillId);
            command.Parameters.AddWithValue("$enabled", enabled ? 1 : 0);
            command.Parameters.AddWithValue("$updatedAt", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyDictionary<string, bool>> GetAllSkillPermissionsAsync(
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var connection = await EnsureConnectionOpenLockedAsync(cancellationToken).ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT skill_id, enabled FROM skill_permissions;";

            var results = new Dictionary<string, bool>(StringComparer.Ordinal);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                results[reader.GetString(0)] = reader.GetInt64(1) != 0;
            }

            return results;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<VitalityState> GetVitalityStateAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var connection = await EnsureConnectionOpenLockedAsync(cancellationToken).ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT energy, hunger, mood, updated_at FROM vitality_state WHERE id = 1;";

            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                return VitalityState.Default();
            }

            var energy = reader.GetDouble(0);
            var hunger = reader.GetDouble(1);
            var mood = reader.GetDouble(2);
            var updatedAtText = reader.GetString(3);
            var updatedAt = DateTimeOffset.TryParse(
                updatedAtText,
                CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind,
                out var parsed)
                ? parsed
                : DateTimeOffset.UtcNow;

            return VitalityState.Create(energy, hunger, mood, updatedAt);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SaveVitalityStateAsync(VitalityState state, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(state);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var connection = await EnsureConnectionOpenLockedAsync(cancellationToken).ConfigureAwait(false);
            var clamped = VitalityState.Create(state.Energy, state.Hunger, state.Mood, state.UpdatedAtUtc);

            await using var command = connection.CreateCommand();
            command.CommandText =
                """
                INSERT INTO vitality_state (id, energy, hunger, mood, updated_at)
                VALUES (1, $energy, $hunger, $mood, $updatedAt)
                ON CONFLICT(id) DO UPDATE SET
                    energy = excluded.energy,
                    hunger = excluded.hunger,
                    mood = excluded.mood,
                    updated_at = excluded.updated_at;
                """;
            command.Parameters.AddWithValue("$energy", clamped.Energy);
            command.Parameters.AddWithValue("$hunger", clamped.Hunger);
            command.Parameters.AddWithValue("$mood", clamped.Mood);
            command.Parameters.AddWithValue("$updatedAt", clamped.UpdatedAtUtc.ToString("O", CultureInfo.InvariantCulture));
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            if (_connection is not null)
            {
                if (!_isInMemory)
                {
                    SqliteConnection.ClearPool(_connection);
                }

                await _connection.DisposeAsync().ConfigureAwait(false);
                _connection = null;
            }
        }
        finally
        {
            _gate.Release();
            _gate.Dispose();
        }
    }

    private async Task<SqliteConnection> EnsureConnectionOpenLockedAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (_connection is null)
        {
            _connection = new SqliteConnection(_connectionString);
            await _connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        }

        return _connection;
    }

    private static async Task UpsertSettingLockedAsync(
        SqliteConnection connection,
        string key,
        string value,
        DateTimeOffset updatedAt,
        CancellationToken cancellationToken,
        SqliteTransaction? transaction = null)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            """
            INSERT INTO app_settings (key, value, updated_at)
            VALUES ($key, $value, $updatedAt)
            ON CONFLICT(key) DO UPDATE SET
                value = excluded.value,
                updated_at = excluded.updated_at;
            """;
        command.Parameters.AddWithValue("$key", key);
        command.Parameters.AddWithValue("$value", value);
        command.Parameters.AddWithValue("$updatedAt", updatedAt.ToString("O", CultureInfo.InvariantCulture));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
