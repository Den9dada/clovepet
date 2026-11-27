using ClovePet.Core.Geometry;
using ClovePet.Core.Persistence;
using ClovePet.Core.Shell;
using ClovePet.Core.Skills;
using Xunit;

namespace ClovePet.Core.Tests.Skills;

public sealed class SkillRegistryTests
{
    [Fact]
    public async Task ExecuteAsync_RejectsUnauthorizedSkillBeforePrepareAnimationOrExecution()
    {
        await using var store = SqlitePersistenceStore.CreateInMemory();
        await store.InitializeAsync();
        await using var runtime = new PetRuntimeController(store, TimeSpan.FromMilliseconds(10));
        await runtime.InitializeAsync();

        var registry = new SkillRegistry(runtime);
        var spy = new RecordingSkill(new SkillDescriptor(
            Id: "file.delete",
            DisplayName: "Recycle File",
            Description: "Moves selected files to the Recycle Bin.",
            Category: SkillCategory.File,
            DefaultEnabled: false,
            RequiresUserConfirmation: true));
        registry.Register(spy);

        var animationStarted = false;
        var impactAwaited = false;
        var feedbackCalled = false;

        var context = SkillExecutionContext.ForUserTrigger(
            SkillTriggerSource.ContextMenu,
            [@"C:\demo\temp.txt"],
            new IntPoint(420, 310),
            animationHooks: new SkillAnimationHooks(
                OnAnimationStartedAsync: (_, _, _) =>
                {
                    animationStarted = true;
                    return ValueTask.CompletedTask;
                },
                WaitForImpactKeyframeAsync: _ =>
                {
                    impactAwaited = true;
                    return ValueTask.CompletedTask;
                },
                OnFeedbackAsync: (_, _, _) =>
                {
                    feedbackCalled = true;
                    return ValueTask.CompletedTask;
                }));

        var result = await registry.ExecuteAsync("file.delete", context);

        Assert.Equal(SkillExecutionStatus.RejectedUnauthorized, result.Status);
        Assert.False(result.IsSuccess);
        Assert.Equal(0, spy.PrepareCallCount);
        Assert.Equal(0, spy.ExecuteCallCount);
        Assert.False(animationStarted);
        Assert.False(impactAwaited);
        Assert.False(feedbackCalled);
        Assert.Empty(registry.GetEnabledSkills());
    }

    [Fact]
    public async Task SkillPermissions_PersistAcrossSqliteRestartsAndFilterEnabledDescriptors()
    {
        await using var store = SqlitePersistenceStore.CreateInMemory();
        await store.InitializeAsync();

        var deleteDescriptor = new SkillDescriptor(
            Id: "file.delete",
            DisplayName: "Recycle File",
            Description: "Moves selected files to the Recycle Bin.",
            Category: SkillCategory.File,
            DefaultEnabled: false,
            RequiresUserConfirmation: true);
        var arrangeDescriptor = new SkillDescriptor(
            Id: "window.tile",
            DisplayName: "Tile Windows",
            Description: "Arranges desktop windows side by side.",
            Category: SkillCategory.Window,
            DefaultEnabled: false,
            RequiresUserConfirmation: false);

        await using (var firstRuntime = new PetRuntimeController(store, TimeSpan.FromMilliseconds(10)))
        {
            await firstRuntime.InitializeAsync();
            var firstRegistry = new SkillRegistry(firstRuntime);
            firstRegistry.Register(new RecordingSkill(deleteDescriptor));
            firstRegistry.Register(new RecordingSkill(arrangeDescriptor));

            firstRegistry.SetSkillPermission("file.delete", enabled: true);
            await firstRuntime.FlushAsync();
        }

        await using (var secondRuntime = new PetRuntimeController(store, TimeSpan.FromMilliseconds(10)))
        {
            await secondRuntime.InitializeAsync();
            var secondRegistry = new SkillRegistry(secondRuntime);
            secondRegistry.Register(new RecordingSkill(deleteDescriptor));
            secondRegistry.Register(new RecordingSkill(arrangeDescriptor));

            Assert.True(secondRegistry.IsSkillEnabled("file.delete"));
            Assert.False(secondRegistry.IsSkillEnabled("window.tile"));

            var enabled = secondRegistry.GetEnabledSkills();
            var only = Assert.Single(enabled);
            Assert.Equal("file.delete", only.Id);
        }
    }

    [Fact]
    public async Task ExecuteAsync_BlocksAutonomousBrainFromUnconfirmedFileSkill_AllowsConfirmedUserTrigger()
    {
        await using var store = SqlitePersistenceStore.CreateInMemory();
        await store.InitializeAsync();
        await using var runtime = new PetRuntimeController(store, TimeSpan.FromMilliseconds(10));
        await runtime.InitializeAsync();

        var registry = new SkillRegistry(runtime);
        var fileSkill = new RecordingSkill(new SkillDescriptor(
            Id: "file.move",
            DisplayName: "Move File",
            Description: "Moves a file to a target folder.",
            Category: SkillCategory.File,
            DefaultEnabled: false,
            RequiresUserConfirmation: true));
        registry.Register(fileSkill);
        registry.SetSkillPermission("file.move", enabled: true);

        var brainContext = SkillExecutionContext.ForBrainRequest(
            filePaths: [@"C:\demo\report.docx"],
            triggerScreenPos: new IntPoint(500, 400));

        var brainResult = await registry.ExecuteAsync("file.move", brainContext);

        Assert.Equal(SkillExecutionStatus.RejectedConfirmationRequired, brainResult.Status);
        Assert.Equal(0, fileSkill.PrepareCallCount);
        Assert.Equal(0, fileSkill.ExecuteCallCount);

        var userContext = SkillExecutionContext.ForUserTrigger(
            SkillTriggerSource.DragAndDrop,
            filePaths: [@"C:\demo\report.docx"],
            triggerScreenPos: new IntPoint(500, 400));

        var userResult = await registry.ExecuteAsync("file.move", userContext);

        Assert.Equal(SkillExecutionStatus.Succeeded, userResult.Status);
        Assert.True(userResult.IsSuccess);
        Assert.Equal(1, fileSkill.PrepareCallCount);
        Assert.Equal(1, fileSkill.ExecuteCallCount);
    }

    [Fact]
    public async Task ExecuteAsync_ExecutesSideEffectOnlyOnImpactKeyframeAndHonorsCancellation()
    {
        await using var store = SqlitePersistenceStore.CreateInMemory();
        await store.InitializeAsync();
        await using var runtime = new PetRuntimeController(store, TimeSpan.FromMilliseconds(10));
        await runtime.InitializeAsync();

        var registry = new SkillRegistry(runtime);
        var events = new List<string>();
        var skill = new RecordingSkill(
            new SkillDescriptor(
                Id: "file.delete",
                DisplayName: "Recycle File",
                Description: "Deletes file on punch impact frame.",
                Category: SkillCategory.File,
                DefaultEnabled: true,
                RequiresUserConfirmation: true),
            onPrepare: () => events.Add("prepare"),
            onExecute: () => events.Add("execute"));
        registry.Register(skill);

        var impactGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var context = SkillExecutionContext.ForUserTrigger(
            SkillTriggerSource.ContextMenu,
            filePaths: [@"C:\demo\old.log"],
            triggerScreenPos: new IntPoint(300, 260),
            animationHooks: new SkillAnimationHooks(
                OnAnimationStartedAsync: (_, _, _) =>
                {
                    events.Add("animation_started");
                    return ValueTask.CompletedTask;
                },
                WaitForImpactKeyframeAsync: async ct =>
                {
                    events.Add("awaiting_impact");
                    await impactGate.Task.WaitAsync(ct);
                    events.Add("impact_reached");
                },
                OnFeedbackAsync: (_, _, _) =>
                {
                    events.Add("feedback");
                    return ValueTask.CompletedTask;
                }));

        var executionTask = registry.ExecuteAsync("file.delete", context);

        // Give the lifecycle a moment to reach the impact gate; side effect MUST NOT run yet.
        await Task.Delay(25);
        Assert.Equal(0, skill.ExecuteCallCount);
        Assert.Equal(["prepare", "animation_started", "awaiting_impact"], events);

        // Release impact keyframe -> side effect executes, then feedback runs.
        impactGate.SetResult();
        var result = await executionTask;

        Assert.Equal(SkillExecutionStatus.Succeeded, result.Status);
        Assert.Equal(
            ["prepare", "animation_started", "awaiting_impact", "impact_reached", "execute", "feedback"],
            events);

        // Cancellation before impact must prevent side effect execution.
        using var cts = new CancellationTokenSource();
        var cancelGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelledContext = SkillExecutionContext.ForUserTrigger(
            SkillTriggerSource.ContextMenu,
            filePaths: [@"C:\demo\keep.log"],
            triggerScreenPos: new IntPoint(300, 260),
            animationHooks: new SkillAnimationHooks(
                WaitForImpactKeyframeAsync: async ct => await cancelGate.Task.WaitAsync(ct)),
            cancellationToken: cts.Token);

        var cancelTask = registry.ExecuteAsync("file.delete", cancelledContext);
        cts.Cancel();
        var cancelResult = await cancelTask;

        Assert.Equal(SkillExecutionStatus.Cancelled, cancelResult.Status);
        Assert.Equal(1, skill.ExecuteCallCount); // Still only 1 from the first run.
    }

    private sealed class RecordingSkill(
        SkillDescriptor descriptor,
        Action? onPrepare = null,
        Action? onExecute = null) : ISkill
    {
        public SkillDescriptor Descriptor { get; } = descriptor;

        public int PrepareCallCount { get; private set; }

        public int ExecuteCallCount { get; private set; }

        public ValueTask PrepareAsync(SkillExecutionContext context)
        {
            PrepareCallCount++;
            onPrepare?.Invoke();
            return ValueTask.CompletedTask;
        }

        public ValueTask<SkillExecutionResult> ExecuteOnImpactAsync(SkillExecutionContext context)
        {
            ExecuteCallCount++;
            onExecute?.Invoke();
            return ValueTask.FromResult(SkillExecutionResult.Succeeded($"Executed {Descriptor.Id}"));
        }
    }
}
