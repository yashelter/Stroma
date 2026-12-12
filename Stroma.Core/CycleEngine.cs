namespace Stroma.Core.Legacy;

// Retained for compatibility with the original ProgramDocument format.

public static class CycleEngine
{
    public static string NormalizeKey(ExercisePlan exercise)
    {
        string raw = string.IsNullOrWhiteSpace(exercise.CanonicalKey) ? exercise.Name : exercise.CanonicalKey;
        return raw.Trim().ToLowerInvariant();
    }

    public static WorkoutPlan ResolveForCycle(WorkoutPlan plan, int cycleNumber)
    {
        if (cycleNumber < 1) { cycleNumber = 1; }
        List<ExercisePlan> resolved = plan.Exercises.Select(ex =>
        {
            if (!string.IsNullOrWhiteSpace(ex.AlternateWithName) && cycleNumber % 2 == 0)
            {
                return ex with { Name = ex.AlternateWithName };
            }
            return ex;
        }).ToList();
        return plan with { Exercises = resolved };
    }

    public static ProgramDocument ApplyRecommendationAcrossCycle(
        ProgramDocument program,
        Guid sourceExerciseId,
        Recommendation recommendation,
        decimal? overrideWeight = null)
    {
        ExercisePlan? source = program.Workouts.SelectMany(w => w.Exercises).FirstOrDefault(e => e.Id == sourceExerciseId);
        if (source == null) { return program; }
        if (recommendation.RequiresReview && !overrideWeight.HasValue) { return program; }

        decimal nextWeight = overrideWeight ?? recommendation.Weight;
        string sourceKey = NormalizeKey(source);
        bool shareWeight = source.UseSharedWeight;

        List<WorkoutPlan> updatedDays = program.Workouts.Select(day => day with
        {
            Exercises = day.Exercises.Select(item =>
            {
                if (item.Id == sourceExerciseId)
                {
                    return item with
                    {
                        Weight = nextWeight,
                        MinReps = recommendation.Reps ?? item.MinReps,
                        Sets = recommendation.Sets ?? item.Sets,
                        TargetDurationSeconds = recommendation.DurationSeconds ?? item.TargetDurationSeconds,
                        TargetDistance = recommendation.Distance ?? item.TargetDistance,
                        WaveIndex = recommendation.WaveIndex ?? item.WaveIndex
                    };
                }
                if (shareWeight && item.UseSharedWeight && NormalizeKey(item) == sourceKey)
                {
                    return item with { Weight = nextWeight };
                }
                return item;
            }).ToList()
        }).ToList();

        return program with { Version = program.Version + 1, Workouts = updatedDays };
    }

    public static (int NextDay, int NextCycleNumber) AdvanceDayAndCycle(
        int currentDay,
        int cycleLength,
        int totalWorkouts,
        int currentCycleNumber,
        bool isCycleDay)
    {
        if (totalWorkouts <= 0) { return (0, Math.Max(1, currentCycleNumber)); }
        int clampedLength = Math.Clamp(cycleLength, 1, totalWorkouts);
        int cycle = Math.Max(1, currentCycleNumber);
        if (!isCycleDay || currentDay < 0 || currentDay >= clampedLength)
        {
            return (Math.Clamp(currentDay, 0, totalWorkouts - 1), cycle);
        }
        int nextDay = (currentDay + 1) % clampedLength;
        int nextCycle = nextDay == 0 ? cycle + 1 : cycle;
        return (nextDay, nextCycle);
    }
}
