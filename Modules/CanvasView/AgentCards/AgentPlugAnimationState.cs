namespace CanvasDesktop.CanvasView;

public readonly record struct AgentPlugAnimationSample(
    double Gear, double Role, double Context, double KnowledgeBrain, double Rules, double Skills, bool IsAnimating)
{
    public static AgentPlugAnimationSample Settled(bool expanded)
    {
        double target = expanded ? 1 : 0;
        return new(target, target, target, target, target, target, false);
    }

    public double Socket(AgentPlugKind kind) => kind switch
    {
        AgentPlugKind.Role => Role,
        AgentPlugKind.Context => Context,
        AgentPlugKind.KnowledgeBrain => KnowledgeBrain,
        AgentPlugKind.Rules => Rules,
        AgentPlugKind.Skills => Skills,
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };
}

public sealed class AgentPlugAnimationState(bool expanded = false)
{
    private const int SegmentDuration = 180;
    private const int SocketStagger = 65;
    private static readonly AgentPlugKind[] Clockwise =
        [AgentPlugKind.Role, AgentPlugKind.Context, AgentPlugKind.KnowledgeBrain, AgentPlugKind.Rules];

    private bool _expanded = expanded;
    private Segment _gear;
    private readonly Segment[] _sockets = new Segment[Enum.GetValues<AgentPlugKind>().Length];
    private long? _end;

    public bool IsAnimating(long now) => _end is { } end && now < end;

    public bool IsSocketAnimating(AgentPlugKind kind, long now)
    {
        var socket = _sockets[(int)kind];
        return IsAnimating(now) && socket.From != (_expanded ? 1 : 0)
            && now < socket.Start + SegmentDuration;
    }

    public void Retarget(bool expanded, long now, bool animate)
    {
        if (!animate)
        {
            _expanded = expanded;
            _end = null;
            return;
        }
        if (expanded == _expanded) return;

        var current = Sample(now);
        _expanded = expanded;
        double target = expanded ? 1 : 0;
        _gear = new(current.Gear, now, false);
        _end = current.Gear != target ? now + SegmentDuration : null;
        long start = now;
        for (int i = 0; i < Clockwise.Length; i++)
        {
            var kind = Clockwise[expanded ? i : Clockwise.Length - 1 - i];
            double from = current.Socket(kind);
            _sockets[(int)kind] = new(from, start, expanded && from < 1);
            if (from == target) continue;
            _end = start + SegmentDuration;
            start += SocketStagger;
        }

        double skillsFrom = current.Socket(AgentPlugKind.Skills);
        long skillsStart = expanded ? now + 162 : now + 32;
        _sockets[(int)AgentPlugKind.Skills] = new(skillsFrom, skillsStart, expanded && skillsFrom < 1);
        if (skillsFrom != target)
            _end = Math.Max(_end ?? 0, skillsStart + SegmentDuration);
    }

    public AgentPlugAnimationSample Sample(long now)
    {
        if (!IsAnimating(now)) return AgentPlugAnimationSample.Settled(_expanded);
        double target = _expanded ? 1 : 0;
        return new(_gear.Sample(now, target),
            _sockets[(int)AgentPlugKind.Role].Sample(now, target),
            _sockets[(int)AgentPlugKind.Context].Sample(now, target),
            _sockets[(int)AgentPlugKind.KnowledgeBrain].Sample(now, target),
            _sockets[(int)AgentPlugKind.Rules].Sample(now, target),
            _sockets[(int)AgentPlugKind.Skills].Sample(now, target), true);
    }

    private readonly record struct Segment(double From, long Start, bool Overshoot)
    {
        public double Sample(long now, double target)
        {
            if (now <= Start) return From;
            if (now >= Start + SegmentDuration) return target;
            double u = (now - Start) / (double)SegmentDuration;
            double v = u - 1;
            double ease = Overshoot
                ? 1 + 2.70158 * v * v * v + 1.70158 * v * v
                : u * u * (3 - 2 * u);
            return Math.Clamp(From + (target - From) * ease, 0, 1.12);
        }
    }
}
