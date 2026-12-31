namespace Stroma.Core;

public sealed class IntervalClock
{
    private readonly IReadOnlyList<TimedInterval> _blocks;
    private DateTimeOffset _until;
    private TimeSpan? _paused;

    public IntervalClock(IReadOnlyList<TimedInterval> blocks, int preparation, DateTimeOffset now)
    {
        _blocks = blocks;
        Actual = Enumerable.Repeat(0, blocks.Count).ToList();
        Preparation = preparation;
        Index = preparation > 0 ? -1 : 0;
        _until = now.AddSeconds(Duration);
    }

    public sealed record Snapshot(int Preparation, int Index, DateTimeOffset Until, TimeSpan? Paused, List<int> Actual);

    public Snapshot Capture() => new(Preparation, Index, _until, _paused, Actual.ToList());

    public static IntervalClock Restore(IReadOnlyList<TimedInterval> blocks, Snapshot saved)
    {
        IntervalClock clock = new(blocks, saved.Preparation, saved.Until)
        {
            Index = saved.Index,
            _until = saved.Until,
            _paused = saved.Paused
        };
        for (int i = 0; i < saved.Actual.Count; i++)
        {
            clock.Actual[i] = saved.Actual[i];
        }
        return clock;
    }

    public int Preparation { get; }
    public int Index { get; private set; }
    public bool Paused => _paused.HasValue;
    public bool Finished => Index >= _blocks.Count;
    public int Duration => Index < 0 ? Preparation : Finished ? 0 : _blocks[Index].Seconds;
    public List<int> Actual { get; }
    public int Remaining(DateTimeOffset now) => Math.Clamp((int)Math.Ceiling((_paused ?? (_until - now)).TotalSeconds), 0, Duration);

    public void Toggle(DateTimeOffset now)
    {
        if (_paused.HasValue)
        {
            _until = now + _paused.Value;
            _paused = null;
        }
        else
        {
            Advance(now);
            _paused = _until - now;
        }
    }

    public void Advance(DateTimeOffset now)
    {
        while (!Finished && !Paused && now >= _until)
        {
            if (Index >= 0)
            {
                Actual[Index] = Duration;
            }
            Index++;
            _until = _until.AddSeconds(Duration);
        }
    }

    public void Skip(DateTimeOffset now)
    {
        if (Finished)
        {
            return;
        }
        if (Index >= 0)
        {
            Actual[Index] = Duration - Remaining(now);
        }
        Index++;
        _paused = null;
        _until = now.AddSeconds(Duration);
    }
}
