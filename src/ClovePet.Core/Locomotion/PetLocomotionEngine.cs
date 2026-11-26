using ClovePet.Core.Avatar;
using ClovePet.Core.Geometry;
using ClovePet.Core.Platform;
using ClovePet.Core.Power;

namespace ClovePet.Core.Locomotion;

public sealed record LocomotionConfig(
    double WalkSpeed = 120.0,
    double RunSpeed = 260.0,
    double DefaultJumpVerticalSpeed = -520.0,
    double Gravity = 1400.0,
    double TerminalFallSpeed = 900.0,
    double SurfaceSnapEpsilon = 1.0,
    double MaxSubstepSeconds = 1.0 / 60.0,
    double ClimbSpeed = 100.0,
    double PounceSpeed = 520.0,
    double EdgeAttachTolerance = 24.0,
    double PounceArrivalTolerance = 8.0,
    double ThrowVelocityWindowSeconds = 0.12,
    double MaxThrowSpeed = 1600.0,
    double MinThrowSpeed = 120.0,
    double ThrowAirDrag = 0.35,
    double ThrowRestitution = 0.45,
    double MaxDangleSwayDegrees = 32.0,
    double DangleSwaySpringStiffness = 38.0,
    double DangleSwayDamping = 6.5,
    double DangleSwayVelocityScale = 0.035);

/// <summary>
/// Deterministic virtual-desktop surface locomotion engine for the Pet.
/// Steps position and state against a <see cref="DesktopSnapshot"/>, reporting
/// <see cref="CurrentAvatarIntent"/>, <see cref="ActivityState"/>, and <see cref="AttachedWindowHandle"/>.
/// </summary>
public sealed class PetLocomotionEngine
{
    private readonly record struct CursorSample(IntPoint Position, double TimestampSeconds);

    private readonly DesktopSurfaceResolver _surfaceResolver;
    private readonly LocomotionConfig _config;
    private readonly List<CursorSample> _grabSamples = [];
    private LocomotionState _state = LocomotionState.Idle;
    private double _positionX;
    private double _positionY;
    private double _velocityX;
    private double _velocityY;
    private AvatarFacing _facing = AvatarFacing.Right;
    private AvatarExpression _expression = AvatarExpression.Neutral;
    private SurfaceSupport? _currentSupport;
    private IntPoint? _pounceTarget;
    private double _grabOffsetX;
    private double _grabOffsetY;
    private double _swayDegrees;
    private double _swayAngularVelocity;
    private double _targetSwayDegrees;
    private bool _grabMovedSinceLastStep;

    public PetLocomotionEngine(
        IntPoint initialAnchor,
        LocomotionConfig? config = null,
        DesktopSurfaceResolver? surfaceResolver = null)
    {
        _config = config ?? new LocomotionConfig();
        _surfaceResolver = surfaceResolver ?? new DesktopSurfaceResolver();
        _positionX = initialAnchor.X;
        _positionY = initialAnchor.Y;
    }

    public static PetLocomotionEngine CreateOnPrimaryWorkArea(
        DesktopSnapshot snapshot,
        LocomotionConfig? config = null,
        DesktopSurfaceResolver? surfaceResolver = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        var primaryMonitor = snapshot.Monitors.FirstOrDefault(m => m.IsPrimary)
            ?? snapshot.Monitors.FirstOrDefault();

        var initialAnchor = primaryMonitor is not null
            ? new IntPoint(
                primaryMonitor.WorkArea.X + (primaryMonitor.WorkArea.Width / 2),
                primaryMonitor.WorkArea.Bottom)
            : new IntPoint(0, 0);

        return new PetLocomotionEngine(initialAnchor, config, surfaceResolver);
    }

    public LocomotionState State => _state;

    public double PositionX => _positionX;

    public double PositionY => _positionY;

    public IntPoint AnchorPosition => new((int)Math.Round(_positionX), (int)Math.Round(_positionY));

    public double VelocityX => _velocityX;

    public double VelocityY => _velocityY;

    public AvatarFacing Facing => _facing;

    public AvatarExpression Expression
    {
        get => _expression;
        set => _expression = value;
    }

    public SurfaceSupport? CurrentSupport => _currentSupport;

    public nint AttachedWindowHandle =>
        _currentSupport is { IsWindow: true } support
            ? support.WindowHandle
            : 0;

    public IntPoint? PounceTarget => _pounceTarget;

    public double DangleSwayDegrees => _swayDegrees;

    public AvatarIntent CurrentAvatarIntent => new(
        MapPose(_state),
        _facing,
        _expression,
        LookTarget: _state == LocomotionState.Pounce ? _pounceTarget : null,
        SwayDegrees: _state == LocomotionState.Grabbed ? _swayDegrees : 0.0);

    public PetActivityState ActivityState => _state switch
    {
        LocomotionState.Walk
        or LocomotionState.Run
        or LocomotionState.Jump
        or LocomotionState.Fall
        or LocomotionState.ClimbWall
        or LocomotionState.Pounce
        or LocomotionState.Glide
        or LocomotionState.Grabbed
        or LocomotionState.Thrown => PetActivityState.Active,
        _ => PetActivityState.Idle,
    };

    public bool IsGrounded => _state is LocomotionState.Idle
        or LocomotionState.Walk
        or LocomotionState.Run
        or LocomotionState.Sit
        or LocomotionState.Lie;

    public void SetIdle()
    {
        if (!IsGrounded)
        {
            return;
        }

        _state = LocomotionState.Idle;
        _velocityX = 0;
        _velocityY = 0;
    }

    public void StartWalk(AvatarFacing facing)
    {
        if (!IsGrounded)
        {
            return;
        }

        _facing = facing;
        _state = LocomotionState.Walk;
        _velocityX = facing == AvatarFacing.Right ? _config.WalkSpeed : -_config.WalkSpeed;
        _velocityY = 0;
    }

    public void StartRun(AvatarFacing facing)
    {
        if (!IsGrounded)
        {
            return;
        }

        _facing = facing;
        _state = LocomotionState.Run;
        _velocityX = facing == AvatarFacing.Right ? _config.RunSpeed : -_config.RunSpeed;
        _velocityY = 0;
    }

    public void Sit()
    {
        if (!IsGrounded)
        {
            return;
        }

        _state = LocomotionState.Sit;
        _velocityX = 0;
        _velocityY = 0;
    }

    public void Lie()
    {
        if (!IsGrounded)
        {
            return;
        }

        _state = LocomotionState.Lie;
        _velocityX = 0;
        _velocityY = 0;
    }

    public bool Jump(double? verticalSpeed = null, double? horizontalSpeed = null)
    {
        if (!IsGrounded)
        {
            return false;
        }

        var jumpVy = verticalSpeed ?? _config.DefaultJumpVerticalSpeed;
        if (jumpVy > 0)
        {
            jumpVy = -jumpVy;
        }

        if (horizontalSpeed.HasValue)
        {
            _velocityX = horizontalSpeed.Value;
            if (horizontalSpeed.Value > 0)
            {
                _facing = AvatarFacing.Right;
            }
            else if (horizontalSpeed.Value < 0)
            {
                _facing = AvatarFacing.Left;
            }
        }

        _velocityY = jumpVy;
        _currentSupport = null;
        _state = LocomotionState.Jump;
        return true;
    }

    public bool StartClimbWall(
        DesktopSnapshot snapshot,
        double verticalDirection = -1.0,
        nint? targetWindowHandle = null,
        SurfaceSupportKind? preferredEdge = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        SurfaceSupport edge;
        if (targetWindowHandle is { } handle && handle != 0)
        {
            if (preferredEdge is SurfaceSupportKind.WindowLeftEdge or SurfaceSupportKind.WindowRightEdge)
            {
                if (!_surfaceResolver.TryFindWindowEdgeByHandle(snapshot, handle, preferredEdge.Value, out edge))
                {
                    return false;
                }
            }
            else
            {
                if (!_surfaceResolver.TryFindWindowEdgeByHandle(snapshot, handle, SurfaceSupportKind.WindowLeftEdge, out var leftEdge)
                    || !_surfaceResolver.TryFindWindowEdgeByHandle(snapshot, handle, SurfaceSupportKind.WindowRightEdge, out var rightEdge))
                {
                    return false;
                }

                edge = Math.Abs(_positionX - leftEdge.EdgeX) <= Math.Abs(_positionX - rightEdge.EdgeX)
                    ? leftEdge
                    : rightEdge;
            }
        }
        else if (!_surfaceResolver.TryFindNearestVerticalEdge(
                     snapshot,
                     _positionX,
                     _positionY,
                     _config.EdgeAttachTolerance,
                     out edge))
        {
            return false;
        }

        _currentSupport = edge;
        _pounceTarget = null;
        _positionX = edge.EdgeX;
        _positionY = Math.Clamp(_positionY, edge.Top, edge.Bottom);
        _facing = edge.Kind == SurfaceSupportKind.WindowLeftEdge
            ? AvatarFacing.Right
            : AvatarFacing.Left;
        _velocityX = 0;
        _velocityY = verticalDirection > 0 ? _config.ClimbSpeed : -_config.ClimbSpeed;
        _state = LocomotionState.ClimbWall;
        return true;
    }

    public bool StartHang(
        DesktopSnapshot snapshot,
        nint? targetWindowHandle = null,
        SurfaceSupportKind? preferredEdge = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        SurfaceSupport edge;
        if (targetWindowHandle is { } handle && handle != 0)
        {
            if (preferredEdge is { } kind && kind != SurfaceSupportKind.MonitorWorkArea)
            {
                if (!_surfaceResolver.TryFindWindowEdgeByHandle(snapshot, handle, kind, out edge))
                {
                    return false;
                }
            }
            else if (!TryPickClosestWindowEdge(snapshot, handle, out edge))
            {
                return false;
            }
        }
        else if (!_surfaceResolver.TryFindNearestHangEdge(
                     snapshot,
                     _positionX,
                     _positionY,
                     _config.EdgeAttachTolerance,
                     out edge))
        {
            return false;
        }

        _currentSupport = edge;
        _pounceTarget = null;
        if (edge.IsVerticalEdge)
        {
            _positionX = edge.EdgeX;
            _positionY = Math.Clamp(_positionY, edge.Top, edge.Bottom);
            _facing = edge.Kind == SurfaceSupportKind.WindowLeftEdge
                ? AvatarFacing.Right
                : AvatarFacing.Left;
        }
        else
        {
            _positionX = Math.Clamp(_positionX, edge.Left, edge.Right);
            _positionY = edge.Y;
        }

        _velocityX = 0;
        _velocityY = 0;
        _state = LocomotionState.Hang;
        return true;
    }

    public void ReleaseEdge()
    {
        if (_state is LocomotionState.ClimbWall or LocomotionState.Hang)
        {
            BeginFall();
        }
    }

    public bool PounceTo(IntPoint target, double? speed = null)
    {
        var dx = target.X - _positionX;
        var dy = target.Y - _positionY;
        var distance = double.Hypot(dx, dy);

        if (dx > 0)
        {
            _facing = AvatarFacing.Right;
        }
        else if (dx < 0)
        {
            _facing = AvatarFacing.Left;
        }

        var pounceSpeed = speed is > 0 ? speed.Value : _config.PounceSpeed;
        _pounceTarget = target;
        _currentSupport = null;
        _state = LocomotionState.Pounce;

        if (distance <= _config.PounceArrivalTolerance)
        {
            _velocityX = 0;
            _velocityY = 0;
        }
        else
        {
            _velocityX = (dx / distance) * pounceSpeed;
            _velocityY = (dy / distance) * pounceSpeed;
        }

        return true;
    }

    public void BeginGrab(IntPoint cursorScreenPosition, double timestampSeconds)
    {
        _currentSupport = null;
        _pounceTarget = null;
        _velocityX = 0;
        _velocityY = 0;
        _grabOffsetX = _positionX - cursorScreenPosition.X;
        _grabOffsetY = _positionY - cursorScreenPosition.Y;
        _swayDegrees = 0;
        _swayAngularVelocity = 0;
        _targetSwayDegrees = 0;
        _grabMovedSinceLastStep = false;
        _grabSamples.Clear();
        _grabSamples.Add(new CursorSample(cursorScreenPosition, timestampSeconds));
        _state = LocomotionState.Grabbed;
    }

    public void UpdateGrab(IntPoint cursorScreenPosition, double timestampSeconds)
    {
        if (_state != LocomotionState.Grabbed)
        {
            return;
        }

        if (_grabSamples.Count > 0)
        {
            var previous = _grabSamples[^1];
            var dt = timestampSeconds - previous.TimestampSeconds;
            if (dt > 1e-6)
            {
                var instVx = (cursorScreenPosition.X - previous.Position.X) / dt;
                _targetSwayDegrees = Math.Clamp(
                    instVx * _config.DangleSwayVelocityScale,
                    -_config.MaxDangleSwayDegrees,
                    _config.MaxDangleSwayDegrees);
                _grabMovedSinceLastStep = Math.Abs(instVx) > 1.0;

                // Blend immediately so callers observing sway after UpdateGrab see smooth response.
                IntegrateSway(Math.Min(dt, _config.MaxSubstepSeconds), _targetSwayDegrees);
            }
        }

        _positionX = cursorScreenPosition.X + _grabOffsetX;
        _positionY = cursorScreenPosition.Y + _grabOffsetY;

        _grabSamples.Add(new CursorSample(cursorScreenPosition, timestampSeconds));
        PruneGrabSamples(timestampSeconds);
    }

    public void ReleaseGrab(double timestampSeconds)
    {
        if (_state != LocomotionState.Grabbed)
        {
            return;
        }

        PruneGrabSamples(timestampSeconds);
        var (vx, vy) = ComputeClampedFlickVelocity(timestampSeconds);

        _grabSamples.Clear();
        _swayDegrees = 0;
        _swayAngularVelocity = 0;
        _targetSwayDegrees = 0;
        _grabMovedSinceLastStep = false;

        var speed = Math.Sqrt((vx * vx) + (vy * vy));
        if (speed < _config.MinThrowSpeed)
        {
            _velocityX = vx;
            _velocityY = Math.Max(0, vy);
            _state = LocomotionState.Fall;
            return;
        }

        _velocityX = vx;
        _velocityY = vy;
        if (Math.Abs(vx) > 1e-3)
        {
            _facing = vx > 0 ? AvatarFacing.Right : AvatarFacing.Left;
        }

        _state = LocomotionState.Thrown;
    }

    public void TeleportTo(IntPoint anchorPosition)
    {
        _positionX = anchorPosition.X;
        _positionY = anchorPosition.Y;
        _velocityX = 0;
        _velocityY = 0;
        _swayDegrees = 0;
        _swayAngularVelocity = 0;
        _targetSwayDegrees = 0;
        _grabMovedSinceLastStep = false;
        _grabSamples.Clear();
        _currentSupport = null;
        _pounceTarget = null;
        _state = LocomotionState.Idle;
    }

    public void Step(double deltaSeconds, DesktopSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        if (deltaSeconds <= 0)
        {
            return;
        }

        var remaining = deltaSeconds;
        var maxSubstep = Math.Max(0.001, _config.MaxSubstepSeconds);
        while (remaining > 0)
        {
            var dt = Math.Min(remaining, maxSubstep);
            remaining -= dt;
            StepSingle(dt, snapshot);
        }
    }

    private void StepSingle(double dt, DesktopSnapshot snapshot)
    {
        if (_state == LocomotionState.Grabbed)
        {
            StepGrabbed(dt);
            return;
        }

        if (_state == LocomotionState.Thrown)
        {
            StepThrown(dt, snapshot);
            return;
        }

        if (IsGrounded)
        {
            StepGrounded(dt, snapshot);
        }
        else if (_state == LocomotionState.ClimbWall)
        {
            StepClimbWall(dt, snapshot);
        }
        else if (_state == LocomotionState.Hang)
        {
            StepHang(dt, snapshot);
        }
        else if (_state == LocomotionState.Pounce)
        {
            StepPounce(dt, snapshot);
        }
        else
        {
            StepAirborne(dt, snapshot);
        }
    }

    private void StepPounce(double dt, DesktopSnapshot snapshot)
    {
        if (_pounceTarget is not { } target)
        {
            BeginFall();
            StepAirborne(dt, snapshot);
            return;
        }

        var previousY = _positionY;
        var dx = target.X - _positionX;
        var dy = target.Y - _positionY;
        var remainingDistance = double.Hypot(dx, dy);
        var stepSpeed = double.Hypot(_velocityX, _velocityY);
        var stepDistance = stepSpeed * dt;

        if (remainingDistance <= stepDistance + _config.PounceArrivalTolerance)
        {
            var arrivedX = (double)target.X;
            if (_surfaceResolver.TryGetHorizontalBounds(snapshot, out var minX, out var maxX))
            {
                arrivedX = Math.Clamp(arrivedX, minX, maxX);
            }

            _positionX = arrivedX;
            _positionY = target.Y;
            _pounceTarget = null;
            _velocityX = 0;
            _velocityY = 0;

            if (_surfaceResolver.TryFindLandingSurface(
                    snapshot,
                    _positionX,
                    _positionY,
                    _positionY,
                    _config.SurfaceSnapEpsilon,
                    out var landingSurface))
            {
                _positionY = landingSurface.Y;
                _currentSupport = landingSurface;
                _state = LocomotionState.Idle;
                return;
            }

            BeginFall();
            return;
        }

        var nextX = _positionX + (_velocityX * dt);
        var nextY = _positionY + (_velocityY * dt);

        if (_surfaceResolver.TryGetHorizontalBounds(snapshot, out var boundMinX, out var boundMaxX))
        {
            nextX = Math.Clamp(nextX, boundMinX, boundMaxX);
        }

        _positionX = nextX;

        if (_velocityY > 0
            && _surfaceResolver.TryFindLandingSurface(
                snapshot,
                _positionX,
                previousY,
                nextY,
                _config.SurfaceSnapEpsilon,
                out var impactSurface))
        {
            _positionY = impactSurface.Y;
            _pounceTarget = null;
            _velocityX = 0;
            _velocityY = 0;
            _currentSupport = impactSurface;
            _state = LocomotionState.Idle;
            return;
        }

        _positionY = nextY;
    }

    private void StepThrown(double dt, DesktopSnapshot snapshot)
    {
        var previousY = _positionY;

        if (_config.ThrowAirDrag > 0)
        {
            _velocityX *= Math.Exp(-_config.ThrowAirDrag * dt);
        }

        _velocityY = Math.Min(_velocityY + (_config.Gravity * dt), _config.TerminalFallSpeed);

        var nextX = _positionX + (_velocityX * dt);
        var nextY = _positionY + (_velocityY * dt);

        var hasVirtualBounds = _surfaceResolver.TryGetVirtualDesktopBounds(snapshot, out var virtualBounds);
        if (hasVirtualBounds)
        {
            var restitution = Math.Clamp(_config.ThrowRestitution, 0.0, 1.0);
            if (nextX < virtualBounds.Left)
            {
                nextX = virtualBounds.Left;
                _velocityX = Math.Abs(_velocityX) * restitution;
            }
            else if (nextX > virtualBounds.Right)
            {
                nextX = virtualBounds.Right;
                _velocityX = -Math.Abs(_velocityX) * restitution;
            }

            var ceilingY = _surfaceResolver.TryGetMonitorWorkAreaAtX(snapshot, nextX, out var monitorWorkArea)
                ? monitorWorkArea.Top
                : virtualBounds.Top;

            if (nextY < ceilingY)
            {
                nextY = ceilingY;
                if (_velocityY < 0)
                {
                    _velocityY = Math.Abs(_velocityY) * restitution;
                }
            }
        }

        _positionX = nextX;

        if (Math.Abs(_velocityX) > 1e-3)
        {
            _facing = _velocityX > 0 ? AvatarFacing.Right : AvatarFacing.Left;
        }

        if (_velocityY >= 0)
        {
            if (_surfaceResolver.TryFindLandingSurface(
                    snapshot,
                    _positionX,
                    previousY,
                    nextY,
                    _config.SurfaceSnapEpsilon,
                    out var landingSurface))
            {
                _positionY = landingSurface.Y;
                _velocityX = 0;
                _velocityY = 0;
                _currentSupport = landingSurface;
                _state = LocomotionState.Idle;
                return;
            }

            if (hasVirtualBounds && nextY >= virtualBounds.Bottom)
            {
                _positionY = virtualBounds.Bottom;
                _velocityX = 0;
                _velocityY = 0;
                _currentSupport = null;
                _state = LocomotionState.Idle;
                return;
            }
        }

        _positionY = nextY;
    }

    private void StepHang(double dt, DesktopSnapshot snapshot)
    {
        if (_currentSupport is not { IsWindow: true, WindowHandle: not 0 } edgeSupport)
        {
            BeginFall();
            StepAirborne(dt, snapshot);
            return;
        }

        if (!_surfaceResolver.TryFindWindowEdgeByHandle(
                snapshot,
                edgeSupport.WindowHandle,
                edgeSupport.Kind,
                out var updatedEdge))
        {
            BeginFall();
            StepAirborne(dt, snapshot);
            return;
        }

        _currentSupport = updatedEdge;
        if (updatedEdge.IsVerticalEdge)
        {
            var windowDeltaY = updatedEdge.Top - edgeSupport.Top;
            _positionX = updatedEdge.EdgeX;
            _positionY = Math.Clamp(_positionY + windowDeltaY, updatedEdge.Top, updatedEdge.Bottom);
        }
        else
        {
            var windowDeltaX = updatedEdge.Left - edgeSupport.Left;
            _positionX = Math.Clamp(_positionX + windowDeltaX, updatedEdge.Left, updatedEdge.Right);
            _positionY = updatedEdge.Y;
        }
    }

    private bool TryPickClosestWindowEdge(DesktopSnapshot snapshot, nint windowHandle, out SurfaceSupport bestEdge)
    {
        ReadOnlySpan<SurfaceSupportKind> candidates =
        [
            SurfaceSupportKind.WindowLeftEdge,
            SurfaceSupportKind.WindowRightEdge,
            SurfaceSupportKind.WindowTop,
            SurfaceSupportKind.WindowBottomEdge,
        ];

        SurfaceSupport? best = null;
        var bestDist = double.MaxValue;
        foreach (var kind in candidates)
        {
            if (!_surfaceResolver.TryFindWindowEdgeByHandle(snapshot, windowHandle, kind, out var candidate))
            {
                bestEdge = default!;
                return false;
            }

            var dist = candidate.IsVerticalEdge
                ? double.Hypot(_positionX - candidate.EdgeX, _positionY - Math.Clamp(_positionY, candidate.Top, candidate.Bottom))
                : double.Hypot(_positionX - Math.Clamp(_positionX, candidate.Left, candidate.Right), _positionY - candidate.Y);

            if (dist < bestDist)
            {
                bestDist = dist;
                best = candidate;
            }
        }

        if (best is not null)
        {
            bestEdge = best;
            return true;
        }

        bestEdge = default!;
        return false;
    }

    private void StepClimbWall(double dt, DesktopSnapshot snapshot)
    {
        if (_currentSupport is not { IsVerticalEdge: true, WindowHandle: not 0 } edgeSupport)
        {
            BeginFall();
            StepAirborne(dt, snapshot);
            return;
        }

        if (!_surfaceResolver.TryFindWindowEdgeByHandle(
                snapshot,
                edgeSupport.WindowHandle,
                edgeSupport.Kind,
                out var updatedEdge))
        {
            BeginFall();
            StepAirborne(dt, snapshot);
            return;
        }

        var windowDeltaY = updatedEdge.Top - edgeSupport.Top;
        _currentSupport = updatedEdge;
        _positionX = updatedEdge.EdgeX;
        _positionY += windowDeltaY + (_velocityY * dt);

        if (_velocityY < 0 && _positionY <= updatedEdge.Top)
        {
            if (_surfaceResolver.TryFindWindowEdgeByHandle(
                    snapshot,
                    updatedEdge.WindowHandle,
                    SurfaceSupportKind.WindowTop,
                    out var topSupport))
            {
                _currentSupport = topSupport;
                _positionX = Math.Clamp(_positionX, topSupport.Left, topSupport.Right);
                _positionY = topSupport.Y;
                _velocityX = 0;
                _velocityY = 0;
                _state = LocomotionState.Idle;
                return;
            }

            BeginFall();
            return;
        }

        if (_velocityY > 0 && _positionY >= updatedEdge.Bottom)
        {
            _positionY = updatedEdge.Bottom;
            BeginFall();
            return;
        }

        _positionY = Math.Clamp(_positionY, updatedEdge.Top, updatedEdge.Bottom);
    }

    private void StepGrabbed(double dt)
    {
        if (_grabMovedSinceLastStep)
        {
            _grabMovedSinceLastStep = false;
            return;
        }

        _targetSwayDegrees = 0;
        IntegrateSway(dt, 0);
    }

    private void IntegrateSway(double dt, double targetDegrees)
    {
        var angularAccel = ((targetDegrees - _swayDegrees) * _config.DangleSwaySpringStiffness)
            - (_swayAngularVelocity * _config.DangleSwayDamping);
        _swayAngularVelocity += angularAccel * dt;
        _swayDegrees = Math.Clamp(
            _swayDegrees + (_swayAngularVelocity * dt),
            -_config.MaxDangleSwayDegrees,
            _config.MaxDangleSwayDegrees);
    }

    private void PruneGrabSamples(double currentTimestampSeconds)
    {
        var window = Math.Max(0.01, _config.ThrowVelocityWindowSeconds);
        var cutoff = currentTimestampSeconds - window;

        // Keep at least the newest sample if all samples are older than cutoff.
        while (_grabSamples.Count > 1 && _grabSamples[0].TimestampSeconds < cutoff)
        {
            _grabSamples.RemoveAt(0);
        }
    }

    private (double Vx, double Vy) ComputeClampedFlickVelocity(double releaseTimestampSeconds)
    {
        if (_grabSamples.Count < 2)
        {
            return (0, 0);
        }

        var latest = _grabSamples[^1];
        var window = Math.Max(0.01, _config.ThrowVelocityWindowSeconds);
        if (releaseTimestampSeconds - latest.TimestampSeconds > window)
        {
            return (0, 0);
        }

        var earliest = _grabSamples[0];
        var span = latest.TimestampSeconds - earliest.TimestampSeconds;
        if (span <= 1e-6)
        {
            return (0, 0);
        }

        var vx = (latest.Position.X - earliest.Position.X) / span;
        var vy = (latest.Position.Y - earliest.Position.Y) / span;

        var maxSpeed = Math.Max(0, _config.MaxThrowSpeed);
        var speed = Math.Sqrt((vx * vx) + (vy * vy));
        if (speed > maxSpeed && speed > 1e-6)
        {
            var scale = maxSpeed / speed;
            vx *= scale;
            vy *= scale;
        }

        return (vx, vy);
    }

    private void StepGrounded(double dt, DesktopSnapshot snapshot)
    {
        // 1. Validate existing support or resolve initial support.
        if (!ValidateOrResolveGroundedSupport(snapshot))
        {
            BeginFall();
            StepAirborne(dt, snapshot);
            return;
        }

        // 2. Apply horizontal motion for Walk / Run.
        if (_state is LocomotionState.Walk or LocomotionState.Run)
        {
            var speed = _state == LocomotionState.Run ? _config.RunSpeed : _config.WalkSpeed;
            _velocityX = _facing == AvatarFacing.Right ? speed : -speed;
            var nextX = _positionX + (_velocityX * dt);

            if (_surfaceResolver.TryGetHorizontalBounds(snapshot, out var minX, out var maxX))
            {
                if (nextX < minX)
                {
                    nextX = minX;
                    _state = LocomotionState.Idle;
                    _velocityX = 0;
                }
                else if (nextX > maxX)
                {
                    nextX = maxX;
                    _state = LocomotionState.Idle;
                    _velocityX = 0;
                }
            }

            _positionX = nextX;

            // 3. Re-validate support after moving horizontally.
            if (!ValidateOrResolveGroundedSupport(snapshot))
            {
                BeginFall();
            }
        }
    }

    private bool ValidateOrResolveGroundedSupport(DesktopSnapshot snapshot)
    {
        if (_currentSupport is { Kind: SurfaceSupportKind.WindowTop } windowSupport)
        {
            if (_surfaceResolver.TryFindWindowTopByHandle(snapshot, windowSupport.WindowHandle, out var updatedWindow)
                && updatedWindow.ContainsX(_positionX))
            {
                _currentSupport = updatedWindow;
                _positionY = updatedWindow.Y;
                return true;
            }

            // Supporting window disappeared, minimized, or moved out from under Pet's X.
            return false;
        }

        // Standing on monitor work area (or initial unattached grounded state).
        if (_surfaceResolver.TryFindMonitorFloorAtX(snapshot, _positionX, out var floor))
        {
            if (_currentSupport is null)
            {
                // Initial support resolution: if standing on floor (within tolerance) attach; if above floor, fall.
                if (Math.Abs(_positionY - floor.Y) <= _config.SurfaceSnapEpsilon)
                {
                    _currentSupport = floor;
                    _positionY = floor.Y;
                    return true;
                }

                // Check if starting directly on a window top.
                if (_surfaceResolver.TryFindLandingSurface(
                        snapshot,
                        _positionX,
                        _positionY,
                        _positionY,
                        _config.SurfaceSnapEpsilon,
                        out var initialSurface))
                {
                    _currentSupport = initialSurface;
                    _positionY = initialSurface.Y;
                    return true;
                }

                return false;
            }

            // Transitioning across monitors with potentially different work-area bottoms:
            if (floor.Y > _positionY + _config.SurfaceSnapEpsilon)
            {
                // New monitor floor is lower -> drop off and fall naturally.
                return false;
            }

            // Same height or higher monitor work area -> step onto it without clipping behind taskbar.
            _currentSupport = floor;
            _positionY = floor.Y;
            return true;
        }

        return false;
    }

    private void StepAirborne(double dt, DesktopSnapshot snapshot)
    {
        var previousY = _positionY;

        _velocityY = Math.Min(_velocityY + (_config.Gravity * dt), _config.TerminalFallSpeed);
        var nextX = _positionX + (_velocityX * dt);
        var nextY = _positionY + (_velocityY * dt);

        if (_surfaceResolver.TryGetHorizontalBounds(snapshot, out var minX, out var maxX))
        {
            if (nextX < minX)
            {
                nextX = minX;
                _velocityX = 0;
            }
            else if (nextX > maxX)
            {
                nextX = maxX;
                _velocityX = 0;
            }
        }

        _positionX = nextX;

        if (_velocityY >= 0)
        {
            _state = LocomotionState.Fall;

            if (_surfaceResolver.TryFindLandingSurface(
                    snapshot,
                    _positionX,
                    previousY,
                    nextY,
                    _config.SurfaceSnapEpsilon,
                    out var landingSurface))
            {
                _positionY = landingSurface.Y;
                _velocityX = 0;
                _velocityY = 0;
                _currentSupport = landingSurface;
                _state = LocomotionState.Idle;
                return;
            }
        }

        _positionY = nextY;
    }

    private void BeginFall()
    {
        _currentSupport = null;
        _pounceTarget = null;
        _state = LocomotionState.Fall;
        if (_velocityY < 0)
        {
            _velocityY = 0;
        }
    }

    private static AvatarPose MapPose(LocomotionState state) => state switch
    {
        LocomotionState.Idle => AvatarPose.Idle,
        LocomotionState.Walk => AvatarPose.Walk,
        LocomotionState.Run => AvatarPose.Run,
        LocomotionState.Sit => AvatarPose.Sit,
        LocomotionState.Lie => AvatarPose.Lie,
        LocomotionState.Jump => AvatarPose.Jump,
        LocomotionState.Fall => AvatarPose.Fall,
        LocomotionState.ClimbWall => AvatarPose.ClimbWall,
        LocomotionState.Hang => AvatarPose.Hang,
        LocomotionState.Pounce => AvatarPose.Pounce,
        LocomotionState.Glide => AvatarPose.Glide,
        LocomotionState.Grabbed => AvatarPose.Grabbed,
        LocomotionState.Thrown => AvatarPose.Thrown,
        _ => AvatarPose.Idle,
    };
}
