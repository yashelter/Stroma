using Stroma.Core;

namespace Stroma.App.Services;

public sealed class SetDraft(ExercisePlan plan, SetInput? previous)
{
    public decimal Weight { get; set; } = previous?.Weight ?? plan.Weight;
    public int Reps { get; set; } = previous?.Reps ?? plan.MinReps;
    public int? DurationSeconds { get; set; } = previous?.DurationSeconds ?? plan.TargetDurationSeconds;
    public decimal? Distance { get; set; } = previous?.Distance ?? plan.TargetDistance;
    public IntervalClock? Clock { get; set; }
    public List<int>? IntervalSeconds { get; set; } = previous?.IntervalSeconds?.ToList() ??
        plan.Intervals?.Select(b => b.Rest ? 0 : b.Seconds).ToList();
    public bool Warmup { get; set; }
    public bool Pain { get; set; }
    public bool TechniqueIssue { get; set; }
}
