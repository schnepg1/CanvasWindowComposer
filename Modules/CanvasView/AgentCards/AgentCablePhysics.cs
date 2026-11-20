namespace CanvasDesktop.CanvasView;

public readonly record struct AgentCableCurve(CanvasPoint Start, CanvasPoint Control1, CanvasPoint Control2, CanvasPoint End)
{
    public CanvasPoint At(double t)
    {
        if (t == 0 || (Start == End && Start == Control1 && Start == Control2)) return Start;
        if (t == 1) return End;
        double u = 1 - t;
        double a = u * u * u, b = 3 * u * u * t, c = 3 * u * t * t, d = t * t * t;
        return new(a * Start.X + b * Control1.X + c * Control2.X + d * End.X,
            a * Start.Y + b * Control1.Y + c * Control2.Y + d * End.Y);
    }
}

/// <summary>A polyline with cumulative world lengths shared by trim, pulses and every viewport.</summary>
public sealed class AgentCablePath
{
    public const int Segments = 32;
    private readonly CanvasPoint[] _points = new CanvasPoint[Segments + 1];
    private readonly double[] _lengths = new double[Segments + 1];

    public AgentCablePath(AgentCableCurve curve)
    {
        Curve = curve;
        _points[0] = curve.Start;
        for (int i = 1; i <= Segments; i++)
        {
            _points[i] = curve.At(i / (double)Segments);
            _lengths[i] = _lengths[i - 1] + double.Hypot(_points[i].X - _points[i - 1].X, _points[i].Y - _points[i - 1].Y);
        }
    }

    public AgentCableCurve Curve { get; }
    public double Length => _lengths[^1];
    public CanvasPoint Point(int index) => _points[index];
    public double Distance(int index) => _lengths[index];

    public CanvasPoint AtDistance(double distance)
    {
        if (distance <= 0) return _points[0];
        if (distance >= Length) return _points[^1];
        int index = Array.BinarySearch(_lengths, distance);
        if (index >= 0) return _points[index];
        int end = ~index;
        double t = (distance - _lengths[end - 1]) / (_lengths[end] - _lengths[end - 1]);
        return new(double.Lerp(_points[end - 1].X, _points[end].X, t),
            double.Lerp(_points[end - 1].Y, _points[end].Y, t));
    }
}

public sealed class AgentCablePhysics
{
    private const int StepsPerSecond = 120;
    private const double Step = 1.0 / StepsPerSecond;
    private const int MaxSteps = 8;
    private CanvasPoint _socket, _target, _midpoint, _velocity;
    private long _timestamp;
    private int _stepRemainder, _quietSteps;
    private bool _initialized;

    public AgentCableCurve CurrentCurve { get; private set; }
    public bool IsSettled { get; private set; } = true;

    public void Reset(CanvasPoint socket, CanvasPoint target, long now)
    {
        _socket = socket;
        _target = target;
        _timestamp = now;
        _stepRemainder = 0;
        _initialized = true;
        Settle(RestShape(socket, target).Goal);
        UpdateCurve();
    }

    public void Advance(CanvasPoint socket, CanvasPoint target, long now)
    {
        if (!_initialized || socket == target)
        {
            Reset(socket, target, now);
            return;
        }
        if (IsSettled && _socket == socket && _target == target)
        {
            _timestamp = Math.Max(_timestamp, now);
            return;
        }

        if (_socket != socket || _target != target)
        {
            _socket = socket;
            _target = target;
            _quietSteps = 0;
            IsSettled = false;
        }

        var (goal, distance) = RestShape(socket, target);
        double maxError = Math.Min(56, distance * 0.25);
        if (!IsSettled) BoundMidpoint(goal, maxError);
        if (now > _timestamp)
        {
            if (!IsSettled)
            {
                // Carry fractional steps in integer units. Discard lag beyond the per-tick budget.
                int elapsed = (int)Math.Min(now - _timestamp, 1000);
                int available = Math.Min(MaxSteps * 1000, elapsed * StepsPerSecond + _stepRemainder);
                _stepRemainder = available % 1000;
                for (int i = 0; i < available / 1000 && !IsSettled; i++)
                    Integrate(goal, maxError);
            }
            _timestamp = now;
        }
        UpdateCurve();
    }

    private void Integrate(CanvasPoint goal, double maxError)
    {
        _velocity = Limit(new(
            _velocity.X + (64 * (goal.X - _midpoint.X) - 12 * _velocity.X) * Step,
            _velocity.Y + (64 * (goal.Y - _midpoint.Y) - 12 * _velocity.Y) * Step), 480);
        _midpoint = new(_midpoint.X + _velocity.X * Step, _midpoint.Y + _velocity.Y * Step);
        BoundMidpoint(goal, maxError);
        bool quiet = double.Hypot(_midpoint.X - goal.X, _midpoint.Y - goal.Y) < 0.25
            && double.Hypot(_velocity.X, _velocity.Y) < 1;
        _quietSteps = quiet ? _quietSteps + 1 : 0;
        if (_quietSteps >= 4) Settle(goal);
    }

    private void BoundMidpoint(CanvasPoint goal, double maxError)
    {
        var error = Limit(new(_midpoint.X - goal.X, _midpoint.Y - goal.Y), maxError);
        _midpoint = new(goal.X + error.X, goal.Y + error.Y);
    }

    private void Settle(CanvasPoint goal)
    {
        _midpoint = goal;
        _velocity = default;
        _quietSteps = _stepRemainder = 0;
        IsSettled = true;
    }

    private static CanvasPoint Limit(CanvasPoint vector, double max)
    {
        double length = double.Hypot(vector.X, vector.Y);
        return length > max ? new(vector.X * (max / length), vector.Y * (max / length)) : vector;
    }

    private static (CanvasPoint Goal, double Distance) RestShape(CanvasPoint socket, CanvasPoint target)
    {
        double dx = target.X - socket.X, dy = target.Y - socket.Y;
        double distance = double.Hypot(dx, dy);
        double q = Math.Clamp((distance - 160) / 480, 0, 1);
        double tension = q * q * (3 - 2 * q);
        double sag = distance > 1 ? Math.Min(96, 0.30 * distance) * (1 - 0.90 * tension) * Math.Abs(dx) / distance : 0;
        return (new(socket.X + dx / 2, socket.Y + dy / 2 + sag), distance);
    }

    private void UpdateCurve()
    {
        double dx = _target.X - _socket.X, dy = _target.Y - _socket.Y;
        double ox = (_midpoint.X - (_socket.X + dx / 2)) * (4.0 / 3);
        double oy = (_midpoint.Y - (_socket.Y + dy / 2)) * (4.0 / 3);
        CurrentCurve = new(_socket, new(_socket.X + dx / 3 + ox, _socket.Y + dy / 3 + oy),
            new(_target.X - dx / 3 + ox, _target.Y - dy / 3 + oy), _target);
    }
}
