using ClovePet.Core.Avatar;
using ClovePet.Core.Domain;
using ClovePet.Core.Locomotion;
using ClovePet.Core.Perception;
using ClovePet.Core.Platform;
using ClovePet.Core.Power;
using ClovePet.Core.Shell;
using ClovePet.Core.Skills;

namespace ClovePet.Core.Brain;

/// <summary>
/// Pure C# coordinator connecting <see cref="IPetBrain"/>, <see cref="PetLocomotionEngine"/>,
/// <see cref="DesktopSnapshotService"/>, <see cref="PetRuntimeController"/>,
/// <see cref="PowerGovernor"/>, and <see cref="ISkillRegistry"/> on a low-frequency decision cadence
/// with zero background polling while idle or sleeping.
/// </summary>
public sealed class PetBrainCoordinator
{
    public static readonly TimeSpan DefaultDecisionInterval = TimeSpan.FromSeconds(4.0);
    private const int WalkArrivalTolerancePx = 6;

    private readonly IPetBrain _brain;
    private readonly PetLocomotionEngine _locomotion;
    private readonly DesktopSnapshotService _snapshotService;
    private readonly PetRuntimeController _runtime;
    private readonly PowerGovernor _powerGovernor;
    private readonly ISkillRegistry _skillRegistry;
    private readonly TimeSpan _decisionInterval;
    private readonly Func<DateTimeOffset> _clock;

    private TimeSpan _decisionAccumulator;
    private int? _walkTargetX;
    private bool _isResting;

    public PetBrainCoordinator(
        IPetBrain brain,
        PetLocomotionEngine locomotion,
        DesktopSnapshotService snapshotService,
        PetRuntimeController runtime,
        PowerGovernor powerGovernor,
        ISkillRegistry skillRegistry,
        TimeSpan? decisionInterval = null,
        Func<DateTimeOffset>? clock = null)
    {
        _brain = brain ?? throw new ArgumentNullException(nameof(brain));
        _locomotion = locomotion ?? throw new ArgumentNullException(nameof(locomotion));
        _snapshotService = snapshotService ?? throw new ArgumentNullException(nameof(snapshotService));
        _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
        _powerGovernor = powerGovernor ?? throw new ArgumentNullException(nameof(powerGovernor));
        _skillRegistry = skillRegistry ?? throw new ArgumentNullException(nameof(skillRegistry));
        _decisionInterval = decisionInterval ?? DefaultDecisionInterval;
        if (_decisionInterval <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(decisionInterval), "Decision interval must be positive.");
        }

        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    public event Action<string>? Spoke;

    public BrainIntent? LastIntent { get; private set; }

    public SkillExecutionResult? LastSkillResult { get; private set; }

    public int DecisionCount { get; private set; }

    public bool IsResting => _isResting;

    public AvatarIntent CurrentAvatarIntent => _isResting
        ? new AvatarIntent(AvatarPose.Sleep, _locomotion.Facing, AvatarExpression.Sleepy)
        : _locomotion.CurrentAvatarIntent;

    public PetActivityState EffectiveActivityState
    {
        get
        {
            var snapshot = _snapshotService.CurrentSnapshot;
            if (IsSleepBackoffActive(snapshot) || _isResting)
            {
                return PetActivityState.Sleeping;
            }

            return _locomotion.ActivityState;
        }
    }

    public async ValueTask TickAsync(TimeSpan elapsed, CancellationToken ct = default)
    {
        if (elapsed <= TimeSpan.Zero)
        {
            return;
        }

        var snapshot = _snapshotService.CurrentSnapshot;

        // Sleep / Focus / Fullscreen backoff: never poll Brain or platform.
        if (IsSleepBackoffActive(snapshot))
        {
            _walkTargetX = null;
            _decisionAccumulator = TimeSpan.Zero;
            _isResting = true;
            _snapshotService.AttachedWindowHandle = null;
            if (_locomotion.IsGrounded && _locomotion.State != LocomotionState.Lie)
            {
                _locomotion.Lie();
            }

            _locomotion.Expression = AvatarExpression.Sleepy;
            _powerGovernor.Update(PetActivityState.Sleeping, snapshot);
            return;
        }

        // Stop walking cleanly once the Pet reaches the Brain-chosen walk target.
        if (_walkTargetX is { } targetX && _locomotion.State == LocomotionState.Walk)
        {
            var currentX = _locomotion.AnchorPosition.X;
            var arrived = Math.Abs(currentX - targetX) <= WalkArrivalTolerancePx
                || (_locomotion.Facing == AvatarFacing.Right && currentX >= targetX)
                || (_locomotion.Facing == AvatarFacing.Left && currentX <= targetX);

            if (arrived)
            {
                _walkTargetX = null;
                _locomotion.SetIdle();
            }
        }
        else if (_locomotion.State != LocomotionState.Walk)
        {
            _walkTargetX = null;
        }

        // Never interrupt user mouse grab or active airborne/climbing/pouncing locomotion.
        if (!CanRequestBrainDecision())
        {
            _powerGovernor.Update(EffectiveActivityState, snapshot);
            return;
        }

        _decisionAccumulator += elapsed;
        if (_decisionAccumulator < _decisionInterval)
        {
            _powerGovernor.Update(EffectiveActivityState, snapshot);
            return;
        }

        _decisionAccumulator = TimeSpan.Zero;

        var context = new BrainContext(
            DesktopSnapshot: snapshot,
            VitalityState: _runtime.Vitality,
            CurrentTime: _clock(),
            AutonomyMode: _runtime.AutonomyMode,
            LocomotionState: _locomotion.State,
            PetAnchor: _locomotion.AnchorPosition,
            AvailableSkills: _skillRegistry.GetEnabledSkills(),
            IsFullscreenBackoff: snapshot.IsFullscreenAppActive);

        var intent = await _brain.DecideAsync(context, ct).ConfigureAwait(false);
        DecisionCount++;
        LastIntent = intent;

        await ApplyIntentAsync(intent, snapshot, ct).ConfigureAwait(false);
        _powerGovernor.Update(EffectiveActivityState, snapshot);
    }

    private bool IsSleepBackoffActive(DesktopSnapshot snapshot) =>
        !_runtime.IsPetVisible
        || _runtime.AutonomyMode == AutonomyMode.Focus
        || snapshot.IsFullscreenAppActive
        || snapshot.IsSessionLocked;

    private bool CanRequestBrainDecision() =>
        _locomotion.State is LocomotionState.Idle
            or LocomotionState.Walk
            or LocomotionState.Sit
            or LocomotionState.Lie
            or LocomotionState.Hang;

    private async ValueTask ApplyIntentAsync(
        BrainIntent intent,
        DesktopSnapshot snapshot,
        CancellationToken ct)
    {
        if (intent.Expression is { } expression)
        {
            _locomotion.Expression = expression;
        }

        switch (intent.Kind)
        {
            case BrainIntentKind.None:
                break;

            case BrainIntentKind.StayIdle:
                _walkTargetX = null;
                _isResting = false;
                if (_locomotion.IsGrounded)
                {
                    _locomotion.SetIdle();
                }

                break;

            case BrainIntentKind.RestOrSleep:
                _walkTargetX = null;
                _isResting = true;
                if (_locomotion.IsGrounded)
                {
                    _locomotion.Lie();
                }

                _locomotion.Expression = intent.Expression ?? AvatarExpression.Sleepy;
                break;

            case BrainIntentKind.WalkTo:
                if (intent.TargetPoint is { } walkTarget && _locomotion.IsGrounded)
                {
                    _isResting = false;
                    var deltaX = walkTarget.X - _locomotion.AnchorPosition.X;
                    if (Math.Abs(deltaX) <= WalkArrivalTolerancePx)
                    {
                        _walkTargetX = null;
                        _locomotion.SetIdle();
                    }
                    else
                    {
                        _walkTargetX = walkTarget.X;
                        _locomotion.StartWalk(deltaX >= 0 ? AvatarFacing.Right : AvatarFacing.Left);
                    }
                }

                break;

            case BrainIntentKind.JumpTo:
                if (intent.TargetPoint is { } jumpTarget && _locomotion.IsGrounded)
                {
                    _walkTargetX = null;
                    _isResting = false;
                    var dx = jumpTarget.X - _locomotion.AnchorPosition.X;
                    var horizontalSpeed = Math.Clamp(dx * 1.2, -320.0, 320.0);
                    _locomotion.Jump(horizontalSpeed: horizontalSpeed);
                }

                break;

            case BrainIntentKind.ClimbWindow:
                if (_runtime.AutonomyMode == AutonomyMode.Free
                    && intent.TargetWindowHandle is { } windowHandle
                    && windowHandle != 0
                    && IsEligibleNonFocusedWindow(snapshot, windowHandle))
                {
                    _walkTargetX = null;
                    _isResting = false;
                    _locomotion.StartClimbWall(snapshot, verticalDirection: -1.0, targetWindowHandle: windowHandle);
                }

                break;

            case BrainIntentKind.PounceTo:
                if (intent.TargetPoint is { } pounceTarget && _runtime.AutonomyMode == AutonomyMode.Free)
                {
                    _walkTargetX = null;
                    _isResting = false;
                    _locomotion.PounceTo(pounceTarget);
                }

                break;

            case BrainIntentKind.InvokeSkill:
                if (!string.IsNullOrWhiteSpace(intent.SkillId))
                {
                    var skillContext = SkillExecutionContext.ForBrainRequest(
                        filePaths: intent.FilePaths,
                        triggerScreenPos: intent.TargetPoint,
                        cancellationToken: ct);
                    LastSkillResult = await _skillRegistry
                        .ExecuteAsync(intent.SkillId, skillContext)
                        .ConfigureAwait(false);
                }

                break;

            case BrainIntentKind.Speak:
                if (!string.IsNullOrWhiteSpace(intent.Utterance))
                {
                    Spoke?.Invoke(intent.Utterance);
                }

                break;
        }
    }

    private static bool IsEligibleNonFocusedWindow(DesktopSnapshot snapshot, nint handle)
    {
        foreach (var window in snapshot.Windows)
        {
            if (window.Handle == handle)
            {
                return !window.IsForeground && DesktopSnapshotService.IsEligibleWindow(window);
            }
        }

        return false;
    }
}
