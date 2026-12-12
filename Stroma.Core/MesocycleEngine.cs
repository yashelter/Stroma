namespace Stroma.Core;

public static class MesocycleEngine
{
    private static readonly IReadOnlyList<string> DefaultTargetRirByWeek = ["3", "2", "2", "1", "0–1"];

    public static string TargetRir(MesocycleState state)
    {
        if (state.IsDeloadWeek)
        {
            return "4–5";
        }
        IReadOnlyList<string> targets = state.TargetRirByWeek is { Count: > 0 }
            ? state.TargetRirByWeek
            : DefaultTargetRirByWeek;
        int index = Math.Clamp(state.CurrentWeek - 1, 0, targets.Count - 1);
        return targets[index];
    }

    public static WorkoutPlan Apply(WorkoutPlan plan, MesocycleState? state)
    {
        if (state is not { IsDeloadWeek: true })
        {
            return plan;
        }
        return plan with { Exercises = plan.Exercises.Select(exercise => Apply(exercise, state)).ToList() };
    }

    public static ExercisePlan Apply(ExercisePlan exercise, MesocycleState? state)
    {
        if (state is not { IsDeloadWeek: true })
        {
            return exercise;
        }
        int sets = Math.Max(1, (int)Math.Ceiling(exercise.Sets * state.DeloadSetFactor));
        decimal weight = exercise.Weight;
        if (exercise.Weight > 0 && exercise.LoadUnit != "time" &&
            exercise.ProgressionMode is not (TrainingProgression.DURATION or TrainingProgression.DISTANCE))
        {
            decimal step = exercise.Step > 0 ? exercise.Step : 1m;
            weight = Math.Clamp(Math.Floor(exercise.Weight * state.DeloadWeightFactor / step) * step,
                Math.Min(exercise.Weight, step), exercise.Weight);
        }
        return exercise with { Sets = sets, Weight = weight, IncreaseAllowed = false };
    }

    public static MesocycleState AdvanceWeek(MesocycleState state, DateTimeOffset now)
    {
        if (state.IsDeloadWeek)
        {
            return state with
            {
                Number = state.Number + 1,
                CurrentWeek = 1,
                IsDeloadWeek = false,
                WeekStartedAt = now
            };
        }
        if (state.CurrentWeek >= state.WorkingWeeks)
        {
            return state with { IsDeloadWeek = true, WeekStartedAt = now };
        }
        return state with { CurrentWeek = state.CurrentWeek + 1, WeekStartedAt = now };
    }

    public static MesocycleState StartEarlyDeload(MesocycleState state, DateTimeOffset now) =>
        state with { IsDeloadWeek = true, WeekStartedAt = now };
}
