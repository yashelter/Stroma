namespace Stroma.Core;

public sealed record TimedInterval(string Name, int Seconds, int Step = 0, bool Rest = false)
{
    public const int MAX_SECONDS = 86400;
    private const int SECONDS_PER_MINUTE = 60;

    public static IReadOnlyList<TimedInterval> For(ExercisePlan plan) =>
        plan.Intervals ?? [new TimedInterval(plan.Name, plan.TargetDurationSeconds!.Value)];

    public static string Format(int seconds) => $"{seconds / SECONDS_PER_MINUTE:00}:{seconds % SECONDS_PER_MINUTE:00}";

    public static bool Valid(IReadOnlyList<TimedInterval> intervals) =>
        intervals.All(b => b != null && !string.IsNullOrWhiteSpace(b.Name) && b.Seconds > 0 &&
            b.Step >= 0 && (!b.Rest || b.Step == 0)) &&
        intervals.Any(b => !b.Rest) && intervals.Sum(b => (long)b.Seconds + b.Step) <= MAX_SECONDS;

    public static int Work(IReadOnlyList<TimedInterval> intervals, IReadOnlyList<int>? actual = null) =>
        intervals.Select((b, i) => b.Rest ? 0 : actual?[i] ?? b.Seconds).Sum();

    public static bool MetTargets(IReadOnlyList<TimedInterval> intervals, SetInput set) =>
        set.IntervalSeconds is { } actual && actual.Count == intervals.Count &&
        intervals.Select((b, i) => b.Rest || actual[i] >= b.Seconds).All(done => done);
}
