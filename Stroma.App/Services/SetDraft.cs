using Stroma.Core;

namespace Stroma.App.Services;

public sealed class SetDraft(ExercisePlan plan, SetInput? previous)
{
    public decimal Weight { get; set; } = previous?.Weight ?? plan.Weight;
    public int Reps { get; set; } = previous?.Reps ?? plan.MinReps;
    public int? DurationSeconds { get; set; } = previous?.DurationSeconds ?? plan.TargetDurationSeconds;
    public decimal? Distance { get; set; } = previous?.Distance ?? plan.TargetDistance;
    public int? Rir { get; set; }
    public bool Warmup { get; set; }
    public bool Pain { get; set; }
    public bool TechniqueIssue { get; set; }
}
