namespace Stroma.Core;

public sealed record CycleStepEdit(decimal Step, CycleStepScope Scope, int Revision, decimal OriginalStep, decimal FollowingStep)
{
    public const decimal MAX_STEP = 50m;

    public static bool IsValid(decimal step, CycleStepScope scope, int stage) =>
        step is >= 0 and <= MAX_STEP && decimal.Round(step, 2) == step &&
        (scope == CycleStepScope.Once || scope == CycleStepScope.UntilEnd && stage > 0 ||
            scope == CycleStepScope.Always && step > 0);

    public static (PoolExercise Exercise, ExerciseProgress Progress, CycleStepEdit Edit) Preview(
        PoolExercise exercise, ExerciseProgress next, decimal step, CycleStepScope scope, CycleStepEdit? prior = null)
    {
        int stage = next.Stage;
        if (exercise.Mode != TrainingProgression.CYCLE || !IsValid(step, scope, stage))
        {
            throw new ArgumentOutOfRangeException(nameof(step));
        }
        decimal original = prior?.OriginalStep ?? exercise.Step;
        decimal following = prior?.FollowingStep ?? (next.CycleWeights is { } weights && stage + 1 < weights.Count
            ? weights[stage + 1] - weights[stage] : original);
        CycleStepEdit edit = new(step, scope, next.Revision, original, following);
        PoolExercise updated = exercise with { Step = scope == CycleStepScope.Always ? step : original };
        if (stage == 0)
        {
            decimal start = next.CycleStart!.Value - (prior?.Step ?? original);
            return (updated, next with { CycleStart = start + step }, edit);
        }
        List<decimal> targets = Enumerable.Range(0, exercise.RepsByStage!.Count)
            .Select(i => TrainingProgression.Resolve(exercise, next with { Stage = i }).Weight).ToList();
        targets[stage] = targets[stage - 1] + step;
        for (int i = stage + 1; i < targets.Count; i++)
        {
            targets[i] = targets[i - 1] + (scope == CycleStepScope.Once ? following : step);
        }
        return (updated, next with { CycleWeights = targets }, edit);
    }
}
