using ClovePet.Core.Domain;
using ClovePet.Core.Persistence;
using Xunit;

namespace ClovePet.Core.Tests;

public sealed class DebouncedPersistenceServiceTests
{
    [Fact]
    public async Task QueueWrites_CoalescesRapidUpdatesAndFlushesAfterDebounceWindow()
    {
        await using var store = SqlitePersistenceStore.CreateInMemory();
        await store.InitializeAsync();
        await using var service = new DebouncedPersistenceService(store, debounceDelay: TimeSpan.FromMilliseconds(40));

        // Burst of rapid mutations should coalesce rather than flushing on every call.
        service.QueueAppSettings(new AppSettings(AutonomyMode.Quiet, PixelScale: 1));
        service.QueueAppSettings(new AppSettings(AutonomyMode.Focus, PixelScale: 2));
        service.QueueAppSettings(new AppSettings(AutonomyMode.Quiet, PixelScale: 3));
        service.QueueSkillPermission("file.delete", enabled: true);
        service.QueueSkillPermission("file.delete", enabled: false);
        service.QueueVitalityState(VitalityState.Create(50, 60, 70));
        service.QueueVitalityState(VitalityState.Create(82.5, 44.0, 91.5));

        // Wait for the debounce window to complete asynchronously.
        await Task.Delay(180);

        var settings = await store.GetAppSettingsAsync();
        var fileDeleteEnabled = await store.GetSkillPermissionAsync("file.delete", defaultValue: true);
        var vitality = await store.GetVitalityStateAsync();

        Assert.Equal(AutonomyMode.Quiet, settings.AutonomyMode);
        Assert.Equal(3, settings.PixelScale);
        Assert.False(fileDeleteEnabled);
        Assert.Equal(82.5, vitality.Energy);
        Assert.Equal(44.0, vitality.Hunger);
        Assert.Equal(91.5, vitality.Mood);
        Assert.Equal(1, service.CompletedFlushCount);
    }

    [Fact]
    public async Task FlushAsync_ImmediatelyPersistsPendingWritesBeforeDebounceExpires()
    {
        await using var store = SqlitePersistenceStore.CreateInMemory();
        await store.InitializeAsync();
        // Long debounce window so only explicit FlushAsync will persist within the test.
        await using var service = new DebouncedPersistenceService(store, debounceDelay: TimeSpan.FromSeconds(10));

        service.QueueAppSettings(new AppSettings(AutonomyMode.Focus, PixelScale: 2));
        service.QueueSkillPermission("window.arrange", enabled: true);
        service.QueueSetting("LastWakeReason", "TrayClick");

        await service.FlushAsync();

        var settings = await store.GetAppSettingsAsync();
        var arrangeEnabled = await store.GetSkillPermissionAsync("window.arrange", defaultValue: false);
        var lastWake = await store.GetSettingAsync("LastWakeReason");

        Assert.Equal(AutonomyMode.Focus, settings.AutonomyMode);
        Assert.Equal(2, settings.PixelScale);
        Assert.True(arrangeEnabled);
        Assert.Equal("TrayClick", lastWake);
    }

    [Fact]
    public async Task DisposeAsync_FlushesPendingWritesCleanlyOnShutdown()
    {
        await using var store = SqlitePersistenceStore.CreateInMemory();
        await store.InitializeAsync();

        await using (var service = new DebouncedPersistenceService(store, debounceDelay: TimeSpan.FromSeconds(10)))
        {
            service.QueueAppSettings(new AppSettings(AutonomyMode.Quiet, PixelScale: 4));
            service.QueueVitalityState(VitalityState.Create(33.0, 44.0, 55.0));
        }

        var settings = await store.GetAppSettingsAsync();
        var vitality = await store.GetVitalityStateAsync();

        Assert.Equal(AutonomyMode.Quiet, settings.AutonomyMode);
        Assert.Equal(4, settings.PixelScale);
        Assert.Equal(33.0, vitality.Energy);
        Assert.Equal(44.0, vitality.Hunger);
        Assert.Equal(55.0, vitality.Mood);
    }
}
