using ClovePet.Core.Domain;
using ClovePet.Core.Persistence;
using Xunit;

namespace ClovePet.Core.Tests;

public sealed class SqlitePersistenceStoreTests
{
    [Fact]
    public async Task InitializeAsync_OnInMemoryDatabase_CreatesSchemaAndReturnsDefaults()
    {
        await using var store = SqlitePersistenceStore.CreateInMemory();
        await store.InitializeAsync();

        var settings = await store.GetAppSettingsAsync();
        var vitality = await store.GetVitalityStateAsync();
        var permissions = await store.GetAllSkillPermissionsAsync();

        Assert.Equal(AutonomyMode.Free, settings.AutonomyMode);
        Assert.Equal(1, settings.PixelScale);
        Assert.Equal(100.0, vitality.Energy);
        Assert.Equal(100.0, vitality.Hunger);
        Assert.Equal(100.0, vitality.Mood);
        Assert.Empty(permissions);
    }

    [Fact]
    public async Task AppSettings_RoundTrip_PersistsAutonomyModePixelScaleAndCustomSettings()
    {
        await using var store = SqlitePersistenceStore.CreateInMemory();
        await store.InitializeAsync();

        await store.SaveAppSettingsAsync(new AppSettings(AutonomyMode.Focus, PixelScale: 3));
        await store.SetSettingAsync("CustomTheme", "Midnight");

        var loaded = await store.GetAppSettingsAsync();
        var customValue = await store.GetSettingAsync("CustomTheme");

        Assert.Equal(AutonomyMode.Focus, loaded.AutonomyMode);
        Assert.Equal(3, loaded.PixelScale);
        Assert.Equal("Midnight", customValue);
    }

    [Fact]
    public async Task SkillPermissions_RoundTrip_PersistsToggleUpdates()
    {
        await using var store = SqlitePersistenceStore.CreateInMemory();
        await store.InitializeAsync();

        Assert.False(await store.GetSkillPermissionAsync("file.delete", defaultValue: false));
        Assert.True(await store.GetSkillPermissionAsync("window.tile", defaultValue: true));

        await store.SetSkillPermissionAsync("file.delete", enabled: true);
        await store.SetSkillPermissionAsync("window.tile", enabled: false);

        Assert.True(await store.GetSkillPermissionAsync("file.delete", defaultValue: false));
        Assert.False(await store.GetSkillPermissionAsync("window.tile", defaultValue: true));

        var all = await store.GetAllSkillPermissionsAsync();
        Assert.Equal(2, all.Count);
        Assert.True(all["file.delete"]);
        Assert.False(all["window.tile"]);

        // Toggle back
        await store.SetSkillPermissionAsync("file.delete", enabled: false);
        Assert.False(await store.GetSkillPermissionAsync("file.delete", defaultValue: true));
    }

    [Fact]
    public async Task VitalityState_RoundTrip_PersistsAndClampsDimensions()
    {
        await using var store = SqlitePersistenceStore.CreateInMemory();
        await store.InitializeAsync();

        var timestamp = new DateTimeOffset(2026, 11, 26, 12, 30, 0, TimeSpan.Zero);
        var state = VitalityState.Create(energy: 65.5, hunger: 42.25, mood: 88.0, updatedAtUtc: timestamp);
        await store.SaveVitalityStateAsync(state);

        var loaded = await store.GetVitalityStateAsync();
        Assert.Equal(65.5, loaded.Energy);
        Assert.Equal(42.25, loaded.Hunger);
        Assert.Equal(88.0, loaded.Mood);
        Assert.Equal(timestamp, loaded.UpdatedAtUtc);

        // Clamping check
        var clamped = VitalityState.Create(energy: 150.0, hunger: -10.0, mood: 50.0, updatedAtUtc: timestamp);
        Assert.Equal(100.0, clamped.Energy);
        Assert.Equal(0.0, clamped.Hunger);
        Assert.Equal(50.0, clamped.Mood);
    }

    [Fact]
    public async Task FileBackedDatabase_InitializesInWalModeAndPersistsAcrossRestarts()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "ClovePetTests", Guid.NewGuid().ToString("N"));
        var dbPath = Path.Combine(tempDir, "clovepet.db");

        try
        {
            await using (var firstRun = SqlitePersistenceStore.CreateFromFile(dbPath))
            {
                await firstRun.InitializeAsync();
                var journalMode = await firstRun.GetJournalModeAsync();
                Assert.Equal("wal", journalMode, ignoreCase: true);

                await firstRun.SaveAppSettingsAsync(new AppSettings(AutonomyMode.Quiet, PixelScale: 2));
                await firstRun.SetSkillPermissionAsync("file.move", enabled: true);
                await firstRun.SaveVitalityStateAsync(VitalityState.Create(72.0, 55.0, 91.0));
            }

            // Simulate application restart with a fresh store instance on the same file.
            await using (var secondRun = SqlitePersistenceStore.CreateFromFile(dbPath))
            {
                await secondRun.InitializeAsync();

                var settings = await secondRun.GetAppSettingsAsync();
                var fileMoveEnabled = await secondRun.GetSkillPermissionAsync("file.move", defaultValue: false);
                var vitality = await secondRun.GetVitalityStateAsync();

                Assert.Equal(AutonomyMode.Quiet, settings.AutonomyMode);
                Assert.Equal(2, settings.PixelScale);
                Assert.True(fileMoveEnabled);
                Assert.Equal(72.0, vitality.Energy);
                Assert.Equal(55.0, vitality.Hunger);
                Assert.Equal(91.0, vitality.Mood);
            }
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                try
                {
                    Directory.Delete(tempDir, recursive: true);
                }
                catch (IOException)
                {
                    // Ignore transient file handle release on Windows temp cleanup.
                }
            }
        }
    }
}
