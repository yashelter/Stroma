namespace Stroma.Core;

public static class TrainingProgression
{
    public const string CYCLE = "cycle";
    public const string MANUAL = "manual";
    public const string DURATION = "duration";
    public const string DISTANCE = "distance";

    public static ExercisePlan Resolve(PoolExercise exercise, ExerciseProgress progress)
    {
        int reps = exercise.RepsByStage is { Count: > 0 } ? exercise.RepsByStage[progress.Stage] : 1;
        decimal weight = (progress.CycleStart ?? exercise.StartWeight) + exercise.Step * progress.Stage;
        return new ExercisePlan(Guid.NewGuid(), exercise.Name, exercise.Sets, reps, reps, weight, exercise.Step,
            exercise.RestSeconds, ProgressionMode: exercise.Mode, LoadUnit: exercise.LoadUnit, CanonicalKey: exercise.Key,
            TargetDurationSeconds: progress.DurationSeconds ?? exercise.DurationSeconds, DurationStep: exercise.DurationStep,
            TargetDistance: progress.Distance ?? exercise.Distance, DistanceStep: exercise.DistanceStep,
            PerDumbbell: exercise.PerDumbbell, Notes: exercise.Notes, ProgressRevision: progress.Revision,
            ExerciseCycle: exercise.Mode == CYCLE ? progress.Cycle : null,
            ExerciseStage: exercise.Mode == CYCLE ? progress.Stage + 1 : null);
    }

    public static (Recommendation Recommendation, ExerciseProgress? Next) Recommend(
        PoolExercise exercise, ExerciseProgress progress, WorkoutDocument workout, ExercisePlan plan,
        IReadOnlyList<WorkoutDocument> history, LegacyExerciseKeys? legacyKeys = null)
    {
        Recommendation current = new(plan.Weight, "Повторите текущую цель.", Reps: plan.MinReps,
            DurationSeconds: plan.TargetDurationSeconds, Distance: plan.TargetDistance);
        if (plan.ProgressRevision != progress.Revision || history.Any(w => IsLater(w, workout) &&
            w.Plan.Exercises.Any(e => e.ProgressRevision == progress.Revision && IsAttempt(w, e, exercise.Key))))
        {
            return (current with { Reason = "Цель или результат упражнения уже обновились." }, null);
        }

        List<SetInput> working = WorkingSets(workout, plan);
        if (!IsAttempt(workout, plan, exercise.Key))
        {
            return (current with { Reason = "Нет рабочих подходов для расчёта." }, null);
        }
        if (working.Any(s => s.Pain || s.TechniqueIssue))
        {
            return (current with { Reason = "Отмечена боль или проблема с техникой. Проверьте нагрузку.", RequiresReview = true }, null);
        }
        if (!plan.IncreaseAllowed || plan.ProgressionMode == MANUAL)
        {
            string reason = plan.IncreaseAllowed ? "Нагрузка задаётся вручную." : "Повышение приостановлено на этапе адаптации.";
            return (current with { Reason = reason }, null);
        }
        List<SetInput> planned = working.Take(plan.Sets).ToList();
        if (planned.Count < plan.Sets || planned.Any(s => s.Weight != plan.Weight))
        {
            return (current with { Reason = "Для перехода нужны все рабочие подходы с целевым весом." }, null);
        }

        ExerciseProgress next = progress with { Revision = progress.Revision + 1 };
        if (plan.ProgressionMode != CYCLE)
        {
            Recommendation metric = Progression.Recommend(plan, planned);
            return metric.DurationSeconds.HasValue || metric.Distance.HasValue
                ? (metric, next with { DurationSeconds = metric.DurationSeconds, Distance = metric.Distance })
                : (current with { Reason = metric.Reason, RequiresReview = metric.RequiresReview }, null);
        }

        decimal start = progress.CycleStart ?? exercise.StartWeight;
        if (planned.Any(s => s.Reps < plan.MinReps))
        {
            (WorkoutDocument Workout, ExercisePlan Plan)? previous = FindPreviousAttempt(history, exercise.Key, workout, legacyKeys);
            if (previous is not { } last || last.Plan.ProgressRevision != plan.ProgressRevision ||
                !WasMiss(last.Workout, last.Plan, plan))
            {
                return (current with { Reason = "Повторите ступень с тем же весом и числом повторов." }, null);
            }
            next = next with { Stage = 0 };
            return Next(exercise, next, "Два недобора подряд. Предлагаем начать цикл с прежнего стартового веса.");
        }

        if (progress.Stage + 1 < exercise.RepsByStage!.Count)
        {
            next = next with { Stage = progress.Stage + 1 };
            return Next(exercise, next, "Цель выполнена. Переходим к следующей ступени.");
        }

        next = next with { Cycle = progress.Cycle + 1, Stage = 0, CycleStart = start + exercise.Step };
        return Next(exercise, next, "Пиковая ступень выполнена. Следующий цикл начнётся на один шаг выше.");
    }

    public static (WorkoutDocument Workout, ExercisePlan Plan)? FindPreviousAttempt(
        IReadOnlyList<WorkoutDocument> history, string key, WorkoutDocument before, LegacyExerciseKeys? legacyKeys = null)
    {
        foreach (WorkoutDocument workout in history.Where(w => IsLater(before, w))
            .OrderByDescending(w => w.CompletedAt).ThenByDescending(w => w.Id))
        {
            ExercisePlan? plan = workout.Plan.Exercises.FirstOrDefault(e => IsAttempt(workout, e, key, legacyKeys));
            if (plan != null)
            {
                return (workout, plan);
            }
        }
        return null;
    }

    private static bool IsLater(WorkoutDocument candidate, WorkoutDocument reference) =>
        candidate.CompletedAt.HasValue && reference.CompletedAt.HasValue &&
        (candidate.CompletedAt > reference.CompletedAt ||
            (candidate.CompletedAt == reference.CompletedAt && candidate.Id.CompareTo(reference.Id) > 0));

    private static bool IsAttempt(WorkoutDocument workout, ExercisePlan plan, string key, LegacyExerciseKeys? legacyKeys = null) =>
        TrainingMigration.HistoryKey(workout, plan, legacyKeys) == key &&
        workout.SkippedExerciseIds?.Contains(plan.Id) != true && workout.Sets.Any(s => s.ExerciseId == plan.Id && !s.Warmup);

    private static List<SetInput> WorkingSets(WorkoutDocument workout, ExercisePlan plan) =>
        workout.Sets.Where(s => s.ExerciseId == plan.Id && !s.Warmup).ToList();

    private static bool WasMiss(WorkoutDocument workout, ExercisePlan previous, ExercisePlan current)
    {
        List<SetInput> working = WorkingSets(workout, previous);
        List<SetInput> planned = working.Take(previous.Sets).ToList();
        return previous.IncreaseAllowed && previous.Sets == current.Sets && previous.Weight == current.Weight &&
            previous.MinReps == current.MinReps && planned.Count >= previous.Sets &&
            working.All(s => !s.Pain && !s.TechniqueIssue) && planned.All(s => s.Weight == current.Weight) &&
            planned.Any(s => s.Reps < current.MinReps);
    }

    private static (Recommendation Recommendation, ExerciseProgress Next) Next(
        PoolExercise exercise, ExerciseProgress progress, string reason)
    {
        decimal start = progress.CycleStart ?? exercise.StartWeight;
        return (new Recommendation(start + exercise.Step * progress.Stage, reason, Reps: exercise.RepsByStage![progress.Stage]), progress);
    }
}
