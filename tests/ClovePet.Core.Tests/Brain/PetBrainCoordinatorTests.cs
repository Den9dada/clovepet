using ClovePet.Core.Avatar;
using ClovePet.Core.Brain;
using ClovePet.Core.Domain;
using ClovePet.Core.Geometry;
using ClovePet.Core.Locomotion;
using ClovePet.Core.Perception;
using ClovePet.Core.Persistence;
using ClovePet.Core.Platform;
using ClovePet.Core.Power;
using ClovePet.Core.Shell;
using ClovePet.Core.Skills;
using ClovePet.Core.Tests.Fakes;
using Xunit;

namespace ClovePet.Core.Tests.Brain;

public sealed class PetBrainCoordinatorTests
{
    [Fact]
    public async Task TickAsync_EnforcesLowFrequencyDecisionCadence_DoesNotPollBrainEveryFrame()
    {
        await using var harness = await TestHarness.CreateAsync(
            new ScriptedBrain(BrainIntent.StayIdle()),
            decisionInterval: TimeSpan.FromSeconds(4));

        // Simulate 30 frames at 100ms each (3.0s total) -> below 4s cadence -> zero Brain calls.
        for (var i = 0; i < 30; i++)
        {
            await harness.Coordinator.TickAsync(TimeSpan.FromMilliseconds(100));
        }

        Assert.Equal(0, harness.Brain.CallCount);
        Assert.Equal(0, harness.Coordinator.DecisionCount);

        // Advance another 1.1s (4.1s total) -> exactly one Brain decision.
        await harness.Coordinator.TickAsync(TimeSpan.FromMilliseconds(1100));

        Assert.Equal(1, harness.Brain.CallCount);
        Assert.Equal(1, harness.Coordinator.DecisionCount);
    }

    [Fact]
    public async Task TickAsync_AppliesWalkToIntentAndStopsAtTarget()
    {
        var brain = new ScriptedBrain(BrainIntent.WalkTo(new IntPoint(1100, 1040)));
        await using var harness = await TestHarness.CreateAsync(
            brain,
            decisionInterval: TimeSpan.FromSeconds(1));

        harness.Locomotion.TeleportTo(new IntPoint(960, 1040));

        await harness.Coordinator.TickAsync(TimeSpan.FromSeconds(1.0));
        Assert.Equal(LocomotionState.Walk, harness.Locomotion.State);
        Assert.Equal(AvatarFacing.Right, harness.Locomotion.Facing);

        // Step locomotion + coordinator until Pet reaches target X=1100.
        for (var i = 0; i < 30; i++)
        {
            harness.Locomotion.Step(0.1, harness.SnapshotService.CurrentSnapshot);
            await harness.Coordinator.TickAsync(TimeSpan.FromMilliseconds(100));
            if (harness.Locomotion.State == LocomotionState.Idle)
            {
                break;
            }
        }

        Assert.Equal(LocomotionState.Idle, harness.Locomotion.State);
        Assert.InRange(harness.Locomotion.AnchorPosition.X, 1090, 1120);
    }

    [Fact]
    public async Task TickAsync_ClimbWindowIntent_BlocksForegroundWindowAndAllowsNonFocusedWindow()
    {
        var focusedWindow = new DesktopWindowInfo(101, "IDE", "devenv", new IntRect(400, 200, 600, 500), 0, false, IsForeground: true, false);
        var backgroundWindow = new DesktopWindowInfo(202, "Notes", "notepad", new IntRect(1100, 250, 400, 400), 1, false, IsForeground: false, false);

        var brain = new ScriptedBrain(
            BrainIntent.ClimbWindow(focusedWindow.Handle),
            BrainIntent.ClimbWindow(backgroundWindow.Handle));

        await using var harness = await TestHarness.CreateAsync(
            brain,
            decisionInterval: TimeSpan.FromSeconds(1));

        harness.Platform.UpsertWindow(focusedWindow, DesktopWindowEventKind.Created);
        harness.Platform.UpsertWindow(backgroundWindow, DesktopWindowEventKind.Created);

        // First decision asks to climb focused window -> coordinator MUST block it.
        await harness.Coordinator.TickAsync(TimeSpan.FromSeconds(1.0));
        Assert.NotEqual(LocomotionState.ClimbWall, harness.Locomotion.State);
        Assert.Equal(0, harness.Locomotion.AttachedWindowHandle);

        // Second decision asks to climb non-focused window -> coordinator allows it.
        await harness.Coordinator.TickAsync(TimeSpan.FromSeconds(1.0));
        Assert.Equal(LocomotionState.ClimbWall, harness.Locomotion.State);
        Assert.Equal(backgroundWindow.Handle, harness.Locomotion.AttachedWindowHandle);
    }

    [Fact]
    public async Task TickAsync_RoutesInvokeSkillThroughSkillRegistry_BlockingUnconfirmedFileSkill()
    {
        var brain = new ScriptedBrain(
            BrainIntent.InvokeSkill("file.delete", [@"C:\demo\important.txt"], new IntPoint(500, 400)));

        await using var harness = await TestHarness.CreateAsync(
            brain,
            decisionInterval: TimeSpan.FromSeconds(1));

        var fileSkill = new StubSkill(new SkillDescriptor(
            Id: "file.delete",
            DisplayName: "Recycle File",
            Description: "Moves file to Recycle Bin.",
            Category: SkillCategory.File,
            DefaultEnabled: false,
            RequiresUserConfirmation: true));
        harness.SkillRegistry.Register(fileSkill);
        harness.SkillRegistry.SetSkillPermission("file.delete", enabled: true);

        await harness.Coordinator.TickAsync(TimeSpan.FromSeconds(1.0));

        Assert.NotNull(harness.Coordinator.LastSkillResult);
        Assert.Equal(SkillExecutionStatus.RejectedConfirmationRequired, harness.Coordinator.LastSkillResult!.Status);
        Assert.Equal(0, fileSkill.ExecuteCount);
    }

    [Fact]
    public async Task TickAsync_InFocusModeOrFullscreenBackoff_SleepsWithZeroBackgroundPlatformPolling()
    {
        var brain = new ScriptedBrain(BrainIntent.WalkTo(new IntPoint(1200, 1040)));
        await using var harness = await TestHarness.CreateAsync(
            brain,
            decisionInterval: TimeSpan.FromSeconds(1));

        harness.Runtime.SetAutonomyMode(AutonomyMode.Focus);
        harness.Platform.ResetCallCounts();

        for (var i = 0; i < 20; i++)
        {
            harness.SnapshotService.Tick(TimeSpan.FromMilliseconds(250));
            await harness.Coordinator.TickAsync(TimeSpan.FromMilliseconds(250));
        }

        Assert.Equal(PowerTier.Sleep, harness.PowerGovernor.CurrentTier);
        Assert.Equal(PetActivityState.Sleeping, harness.Coordinator.EffectiveActivityState);
        Assert.Equal(0, harness.Brain.CallCount);
        Assert.Equal(0, harness.Platform.GetSnapshotCallCount);
        Assert.Equal(0, harness.Platform.TryGetWindowBoundsCallCount);

        // Also verify fullscreen backoff in Free mode.
        harness.Runtime.SetAutonomyMode(AutonomyMode.Free);
        harness.Platform.SetFullscreenAppActive(true);
        harness.Platform.ResetCallCounts();

        for (var i = 0; i < 10; i++)
        {
            harness.SnapshotService.Tick(TimeSpan.FromMilliseconds(250));
            await harness.Coordinator.TickAsync(TimeSpan.FromMilliseconds(250));
        }

        Assert.Equal(PowerTier.Sleep, harness.PowerGovernor.CurrentTier);
        Assert.Equal(0, harness.Brain.CallCount);
        Assert.Equal(0, harness.Platform.GetSnapshotCallCount);
        Assert.Equal(0, harness.Platform.TryGetWindowBoundsCallCount);
    }

    [Fact]
    public async Task TickAsync_WhileUserGrabsPet_DoesNotInterruptGrabbedLocomotion()
    {
        var brain = new ScriptedBrain(BrainIntent.WalkTo(new IntPoint(1200, 1040)));
        await using var harness = await TestHarness.CreateAsync(
            brain,
            decisionInterval: TimeSpan.FromSeconds(1));

        harness.Locomotion.BeginGrab(new IntPoint(960, 1000), timestampSeconds: 0.0);

        await harness.Coordinator.TickAsync(TimeSpan.FromSeconds(2.0));

        Assert.Equal(LocomotionState.Grabbed, harness.Locomotion.State);
        Assert.Equal(0, harness.Brain.CallCount);
    }

    [Fact]
    public async Task TickAsync_SwitchingToFocusWhileAttachedToWindow_ClearsAttachmentStopsPollingAndEmitsSleepingIntent()
    {
        var window = new DesktopWindowInfo(303, "Notes", "notepad", new IntRect(400, 500, 400, 300), 1, false, IsForeground: false, false);
        var brain = new ScriptedBrain(BrainIntent.StayIdle());
        await using var harness = await TestHarness.CreateAsync(
            brain,
            decisionInterval: TimeSpan.FromSeconds(1));

        harness.Platform.UpsertWindow(window, DesktopWindowEventKind.Created);
        harness.Locomotion.TeleportTo(new IntPoint(500, 500));
        harness.Locomotion.Step(1.0 / 60.0, harness.SnapshotService.CurrentSnapshot);
        harness.SnapshotService.AttachedWindowHandle = harness.Locomotion.AttachedWindowHandle;

        Assert.Equal((nint)303, harness.SnapshotService.AttachedWindowHandle);

        // Switch to Focus mode while attached to the window.
        harness.Runtime.SetAutonomyMode(AutonomyMode.Focus);
        await harness.Coordinator.TickAsync(TimeSpan.FromMilliseconds(50));

        // Attachment must be cleared immediately and sleeping intent emitted.
        Assert.Null(harness.SnapshotService.AttachedWindowHandle);
        Assert.Equal(AvatarPose.Sleep, harness.Coordinator.CurrentAvatarIntent.Pose);
        Assert.Equal(AvatarExpression.Sleepy, harness.Coordinator.CurrentAvatarIntent.Expression);

        // Subsequent ticks must perform zero 12.5 Hz attached-window polling.
        harness.Platform.ResetCallCounts();
        for (var i = 0; i < 20; i++)
        {
            harness.SnapshotService.Tick(TimeSpan.FromMilliseconds(100));
            await harness.Coordinator.TickAsync(TimeSpan.FromMilliseconds(100));
        }

        Assert.Equal(0, harness.Platform.TryGetWindowBoundsCallCount);
        Assert.Equal(0, harness.Platform.GetSnapshotCallCount);
        Assert.Equal(PowerTier.Sleep, harness.PowerGovernor.CurrentTier);
    }

    private sealed class ScriptedBrain : IPetBrain
    {
        private readonly Queue<BrainIntent> _intents;
        private readonly BrainIntent _fallback;

        public ScriptedBrain(params BrainIntent[] intents)
        {
            _intents = new Queue<BrainIntent>(intents);
            _fallback = intents.Length > 0 ? intents[^1] : BrainIntent.StayIdle();
        }

        public int CallCount { get; private set; }

        public ValueTask<BrainIntent> DecideAsync(BrainContext context, CancellationToken ct = default)
        {
            CallCount++;
            var next = _intents.Count > 0 ? _intents.Dequeue() : _fallback;
            return ValueTask.FromResult(next);
        }
    }

    private sealed class StubSkill(SkillDescriptor descriptor) : ISkill
    {
        public SkillDescriptor Descriptor { get; } = descriptor;

        public int ExecuteCount { get; private set; }

        public ValueTask PrepareAsync(SkillExecutionContext context) => ValueTask.CompletedTask;

        public ValueTask<SkillExecutionResult> ExecuteOnImpactAsync(SkillExecutionContext context)
        {
            ExecuteCount++;
            return ValueTask.FromResult(SkillExecutionResult.Succeeded("done"));
        }
    }

    private sealed class TestHarness : IAsyncDisposable
    {
        private TestHarness(
            SqlitePersistenceStore store,
            PetRuntimeController runtime,
            FakeDesktopPlatform platform,
            DesktopSnapshotService snapshotService,
            PowerGovernor powerGovernor,
            PetLocomotionEngine locomotion,
            SkillRegistry skillRegistry,
            ScriptedBrain brain,
            PetBrainCoordinator coordinator)
        {
            Store = store;
            Runtime = runtime;
            Platform = platform;
            SnapshotService = snapshotService;
            PowerGovernor = powerGovernor;
            Locomotion = locomotion;
            SkillRegistry = skillRegistry;
            Brain = brain;
            Coordinator = coordinator;
        }

        public SqlitePersistenceStore Store { get; }
        public PetRuntimeController Runtime { get; }
        public FakeDesktopPlatform Platform { get; }
        public DesktopSnapshotService SnapshotService { get; }
        public PowerGovernor PowerGovernor { get; }
        public PetLocomotionEngine Locomotion { get; }
        public SkillRegistry SkillRegistry { get; }
        public ScriptedBrain Brain { get; }
        public PetBrainCoordinator Coordinator { get; }

        public static async Task<TestHarness> CreateAsync(ScriptedBrain brain, TimeSpan decisionInterval)
        {
            var store = SqlitePersistenceStore.CreateInMemory();
            await store.InitializeAsync();
            var runtime = new PetRuntimeController(store, TimeSpan.FromMilliseconds(10));
            await runtime.InitializeAsync();

            var platform = new FakeDesktopPlatform();
            var snapshotService = new DesktopSnapshotService(platform);
            var powerGovernor = new PowerGovernor(platform);
            var locomotion = PetLocomotionEngine.CreateOnPrimaryWorkArea(snapshotService.CurrentSnapshot);
            var skillRegistry = new SkillRegistry(runtime);

            var coordinator = new PetBrainCoordinator(
                brain,
                locomotion,
                snapshotService,
                runtime,
                powerGovernor,
                skillRegistry,
                decisionInterval: decisionInterval);

            return new TestHarness(
                store,
                runtime,
                platform,
                snapshotService,
                powerGovernor,
                locomotion,
                skillRegistry,
                brain,
                coordinator);
        }

        public async ValueTask DisposeAsync()
        {
            SnapshotService.Dispose();
            await Runtime.DisposeAsync();
            await Store.DisposeAsync();
        }
    }
}
