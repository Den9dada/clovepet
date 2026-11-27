using ClovePet.Core.Domain;
using ClovePet.Core.Geometry;
using ClovePet.Core.Ipc;
using ClovePet.Core.Persistence;
using ClovePet.Core.Platform;
using ClovePet.Core.Shell;
using Xunit;

namespace ClovePet.Core.Tests;

public sealed class PetRuntimeControllerTests
{
    [Fact]
    public async Task AutonomyModeAndPixelScaleChanges_PersistAcrossControllerRestarts()
    {
        await using var store = SqlitePersistenceStore.CreateInMemory();
        await store.InitializeAsync();

        await using (var firstSession = new PetRuntimeController(store, TimeSpan.FromMilliseconds(20)))
        {
            await firstSession.InitializeAsync();
            Assert.Equal(AutonomyMode.Free, firstSession.AutonomyMode);
            Assert.Equal(1, firstSession.PixelScale);

            firstSession.SetAutonomyMode(AutonomyMode.Focus);
            firstSession.SetPixelScale(2);
            firstSession.SetSkillPermission("file.delete", enabled: true);
            firstSession.UpdateVitality(VitalityState.Create(77.5, 64.0, 89.0));

            await firstSession.FlushAsync();
        }

        await using (var secondSession = new PetRuntimeController(store, TimeSpan.FromMilliseconds(20)))
        {
            await secondSession.InitializeAsync();

            Assert.Equal(AutonomyMode.Focus, secondSession.AutonomyMode);
            Assert.Equal(2, secondSession.PixelScale);
            Assert.True(secondSession.IsSkillEnabled("file.delete"));
            Assert.Equal(77.5, secondSession.Vitality.Energy);
            Assert.Equal(64.0, secondSession.Vitality.Hunger);
            Assert.Equal(89.0, secondSession.Vitality.Mood);
        }
    }

    [Fact]
    public async Task TrayVisibilityToggleAndIpcWake_UpdateVisibilityAndStatusSummary()
    {
        await using var store = SqlitePersistenceStore.CreateInMemory();
        await store.InitializeAsync();
        await using var controller = new PetRuntimeController(store, TimeSpan.FromMilliseconds(20));
        await controller.InitializeAsync();

        var wakeCount = 0;
        controller.WakeRequested += () => wakeCount++;

        Assert.True(controller.IsPetVisible);
        Assert.Contains("Visible", controller.GetStatusSummary());
        Assert.Contains("Free", controller.GetStatusSummary());

        controller.TogglePetVisibility();
        Assert.False(controller.IsPetVisible);
        Assert.Contains("Hidden", controller.GetStatusSummary());

        controller.HandleIpcMessage(IpcMessage.CreateWake());
        Assert.True(controller.IsPetVisible);
        Assert.Equal(1, wakeCount);
        Assert.Contains("Visible", controller.GetStatusSummary());
    }

    [Fact]
    public async Task HandleIpcMessage_ForSkillTrigger_DispatchesPayloadToSubscribers()
    {
        await using var store = SqlitePersistenceStore.CreateInMemory();
        await store.InitializeAsync();
        await using var controller = new PetRuntimeController(store, TimeSpan.FromMilliseconds(20));
        await controller.InitializeAsync();

        SkillTriggerPayload? observed = null;
        controller.SkillTriggerRequested += payload => observed = payload;

        var expected = new SkillTriggerPayload("file.move", [@"C:\demo\note.txt"], new IntPoint(320, 240));
        controller.HandleIpcMessage(IpcMessage.CreateSkillTrigger(expected));

        Assert.Equal(expected, observed);
    }

    [Fact]
    public async Task GetStatusSummary_WithLiveRuntimeStats_IncludesPowerTierFpsAndRam()
    {
        await using var store = SqlitePersistenceStore.CreateInMemory();
        await store.InitializeAsync();
        await using var controller = new PetRuntimeController(store, TimeSpan.FromMilliseconds(20));
        await controller.InitializeAsync();
        controller.SetPixelScale(3);
        controller.SetAutonomyMode(AutonomyMode.Quiet);

        var summary = controller.GetStatusSummary(PowerTier.Idle, fps: 15.0, workingSetMb: 64.5);

        Assert.Contains("Quiet", summary);
        Assert.Contains("3x", summary);
        Assert.Contains("Idle", summary);
        Assert.Contains("15 FPS", summary);
        Assert.Contains("64.5 MB", summary);
    }
}
