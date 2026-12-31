namespace Stroma.Core;

public static class TrainingProgression
{
    public const string CYCLE = "cycle";
    public const string DOUBLE = "double";
    public const string MANUAL = "manual";
    public const string DURATION = "duration";
    public const string DISTANCE = "distance";

    public static ExercisePlan Resolve(PoolExercise exercise, ExerciseProgress progress)
    {
        int increases = exercise.DurationStep > 0 && progress.DurationSeconds is int current && exercise.DurationSeconds is int initial
            ? Math.Max(0, (current - initial) / exercise.DurationStep) : 0;
        List<TimedInterval>? intervals = exercise.Intervals?.Select(b => b with { Seconds = b.Seconds + increases * b.Step }).ToList();
        bool isDouble = exercise.Mode == DOUBLE;
        int minReps = isDouble
            ? (exercise.MinReps ?? 8)
            : (exercise.RepsByStage is { Count: > 0 } ? exercise.RepsByStage[progress.Stage] : 1);
        int maxReps = isDouble ? (exercise.MaxReps ?? 12) : minReps;
        decimal weight = exercise.Mode is DOUBLE or MANUAL
            ? (progress.WorkingWeight ?? exercise.StartWeight)
            : progress.CycleWeights?[progress.Stage] ?? (progress.CycleStart ?? exercise.StartWeight) + exercise.Step * progress.Stage;
        int sets = exercise.Mode == CYCLE && exercise.SetsByStage != null ? exercise.SetsByStage[progress.Stage] : exercise.Sets;
        return new ExercisePlan(Guid.NewGuid(), exercise.Name, sets, minReps, maxReps, weight, exercise.Step,
            exercise.RestSeconds, ProgressionMode: exercise.Mode, LoadUnit: exercise.LoadUnit, CanonicalKey: exercise.Key,
            TargetDurationSeconds: progress.DurationSeconds ?? exercise.DurationSeconds, DurationStep: exercise.DurationStep,
            TargetDistance: progress.Distance ?? exercise.Distance, DistanceStep: exercise.DistanceStep,
            PerDumbbell: exercise.PerDumbbell, Notes: exercise.Notes, ProgressRevision: progress.Revision,
            ExerciseCycle: exercise.Mode == CYCLE ? progress.Cycle : null,
            ExerciseStage: exercise.Mode == CYCLE ? progress.Stage + 1 : null,
            Muscles: exercise.Muscles, Intervals: intervals);
    }

    public static ExerciseProgress ChangeWorkingWeight(PoolExercise exercise, ExerciseProgress progress, decimal weight)
    {
        if (exercise.Mode is not (CYCLE or DOUBLE or MANUAL) || weight < 0 ||
            weight == 0 && exercise.LoadUnit != "bodyweight" && exercise.Mode != MANUAL)
        {
            throw new ArgumentOutOfRangeException(nameof(weight));
        }

        decimal delta = weight - Resolve(exercise, progress).Weight;
        if (delta == 0)
        {
            return progress;
        }
        ExerciseProgress next = progress with { Revision = progress.Revision + 1 };
        if (exercise.Mode != CYCLE)
        {
            return next with { WorkingWeight = weight };
        }

        List<decimal> weights = Enumerable.Range(0, exercise.RepsByStage!.Count)
            .Select(i => Resolve(exercise, progress with { Stage = i }).Weight + (i >= progress.Stage ? delta : 0))
            .ToList();
        return next with { CycleWeights = weights };
    }

    public static (Recommendation Recommendation, ExerciseProgress? Next) Recommend(
        PoolExercise exercise, ExerciseProgress progress, WorkoutDocument workout, ExercisePlan plan,
        IReadOnlyList<WorkoutDocument> history, LegacyExerciseKeys? legacyKeys = null)
    {
        Recommendation current = new(plan.Weight, "Повторите текущую цель.", Reps: plan.MinReps,
            DurationSeconds: plan.TargetDurationSeconds, Distance: plan.TargetDistance);
        if (plan.SessionOnly)
        {
            return (current with { Reason = "Разовая цель. Прогресс упражнения сохранён." }, null);
        }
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
        if (workout.Sets.Any(s => s.ExerciseId == plan.Id && (s.Pain || s.TechniqueIssue)))
        {
            return (current with { Reason = "Отмечена боль или проблема с техникой. Проверьте нагрузку.", RequiresReview = true }, null);
        }
        if (!plan.IncreaseAllowed || plan.ProgressionMode == MANUAL)
        {
            string reason = !plan.IncreaseAllowed
                ? (workout.IsDeload
                    ? "Разгрузочная неделя (делоуд) — рабочий вес сохранён."
                    : "Повышение приостановлено на этапе адаптации.")
                : "Нагрузка задаётся вручную.";
            return (current with { Reason = reason }, null);
        }
        List<SetInput> planned = working.Take(plan.Sets).ToList();
        if (planned.Count < plan.Sets || planned.Any(s => s.Weight != plan.Weight))
        {
            string reason = plan.ProgressionMode == DURATION
                ? "Для повышения длительности завершите все рабочие подходы."
                : "Для перехода нужны все рабочие подходы с целевым весом.";
            return (current with { Reason = reason }, null);
        }

        ExerciseProgress next = progress with { Revision = progress.Revision + 1 };
        if (plan.ProgressionMode == DOUBLE)
        {
            if (planned.All(s => s.Reps >= plan.MaxReps))
            {
                decimal nextWeight = plan.Weight + exercise.Step;
                return (new Recommendation(nextWeight,
                        "Все подходы закрыли верх диапазона — повышаем вес и возвращаемся к нижней границе повторений.",
                        Reps: plan.MinReps),
                    next with { WorkingWeight = nextWeight });
            }

            (WorkoutDocument Workout, ExercisePlan Plan)? prev1 =
                FindPreviousAttempt(history, exercise.Key, workout, legacyKeys, ignoreDeload: true);
            if (prev1 is { } p1 && TryGetCleanDoubleAttempt(p1.Workout, p1.Plan, plan, out int prev1Reps))
            {
                int currentReps = planned.Sum(s => s.Reps);
                if (currentReps > prev1Reps)
                {
                    int delta = currentReps - prev1Reps;
                    return (current with { Reason = $"+{delta} повт. к прошлому разу — держите вес, цель закрыть все подходы по {plan.MaxReps}." }, null);
                }

                (WorkoutDocument Workout, ExercisePlan Plan)? prev2 =
                    FindPreviousAttempt(history, exercise.Key, p1.Workout, legacyKeys, ignoreDeload: true);
                if (prev2 is { } p2 && TryGetCleanDoubleAttempt(p2.Workout, p2.Plan, plan, out int prev2Reps) &&
                    prev1Reps <= prev2Reps)
                {
                    return (current with
                    {
                        Reason = "2 тренировки подряд без роста повторений — проверьте сон, питание и отдых между подходами.",
                        IsStagnating = true
                    }, null);
                }

                return (current with { Reason = $"Без прибавки к прошлому разу — держите вес, цель закрыть все подходы по {plan.MaxReps}." }, null);
            }

            return (current with { Reason = $"Держите вес, цель закрыть все подходы по {plan.MaxReps}." }, null);
        }

        if (plan.ProgressionMode != CYCLE)
        {
            Recommendation metric = RecommendMetric(plan, planned);
            return metric.DurationSeconds.HasValue || metric.Distance.HasValue
                ? (metric, next with { DurationSeconds = metric.DurationSeconds, Distance = metric.Distance })
                : (current with { Reason = metric.Reason, RequiresReview = metric.RequiresReview }, null);
        }

        if (planned.Any(s => s.Reps < plan.MinReps))
        {
            (WorkoutDocument Workout, ExercisePlan Plan)? previous = FindPreviousAttempt(history, exercise.Key, workout, legacyKeys);
            if (previous is not { } last || last.Plan.ProgressRevision != plan.ProgressRevision ||
                !WasMiss(last.Workout, last.Plan, plan))
            {
                return (current with { Reason = "Повторите ступень с тем же весом и числом повторов." }, null);
            }
            next = next with { Stage = 0, CycleWeights = null };
            return Next(exercise, next, "Два недобора подряд. Предлагаем начать цикл с прежнего стартового веса.", requiresReview: true);
        }

        next = AdvanceCycle(exercise, progress);
        return Next(exercise, next, next.Stage == 0
            ? "Пиковая ступень выполнена. Следующий цикл начнётся на один шаг выше."
            : "Цель выполнена. Переходим к следующей ступени.");
    }

    public static ExercisePlan NextCycleTarget(PoolExercise exercise, ExerciseProgress progress) =>
        Resolve(exercise, AdvanceCycle(exercise, progress));

    private static ExerciseProgress AdvanceCycle(PoolExercise exercise, ExerciseProgress progress)
    {
        if (exercise.Mode != CYCLE || exercise.RepsByStage is not { Count: > 0 })
        {
            throw new ArgumentException("Expected a cycle exercise with stages.", nameof(exercise));
        }

        ExerciseProgress next = progress with { Revision = progress.Revision + 1 };
        if (progress.Stage + 1 < exercise.RepsByStage.Count)
        {
            return next with { Stage = progress.Stage + 1 };
        }

        decimal start = progress.CycleStart ?? exercise.StartWeight;
        return next with { Cycle = progress.Cycle + 1, Stage = 0, CycleStart = start + exercise.Step, CycleWeights = null };
    }

    public static (WorkoutDocument Workout, ExercisePlan Plan)? FindPreviousAttempt(
        IReadOnlyList<WorkoutDocument> history, string key, WorkoutDocument before,
        LegacyExerciseKeys? legacyKeys = null, bool ignoreDeload = true)
    {
        foreach (WorkoutDocument workout in history.Where(w => (!ignoreDeload || !w.IsDeload) && IsLater(before, w))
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
        !plan.SessionOnly && TrainingMigration.HistoryKey(workout, plan, legacyKeys) == key &&
        workout.SkippedExerciseIds?.Contains(plan.Id) != true && workout.Sets.Any(s => s.ExerciseId == plan.Id && !s.Warmup);

    internal static Recommendation RecommendMetric(ExercisePlan plan, IReadOnlyList<SetInput> working)
    {
        if (plan.ProgressionMode == DURATION)
        {
            if (plan.DurationStep == 0)
            {
                return new(plan.Weight, "Фиксированная длительность. Повторите цель.");
            }
            if (plan.Intervals is { } blocks && working.Any(s => !TimedInterval.MetTargets(blocks, s)))
            {
                return new(plan.Weight, "Выполните каждый рабочий интервал полностью во всех подходах.");
            }
            if (plan.Intervals is { } targets && !TimedInterval.Valid(targets))
            {
                return new(plan.Weight, "Достигнут предел длительности подхода.");
            }
            if (plan.TargetDurationSeconds is not > 0 || plan.DurationStep <= 0 || working.Any(s => !s.DurationSeconds.HasValue))
            {
                return new(plan.Weight, "Недостаточно данных о длительности.");
            }
            if (working.Any(s => s.DurationSeconds < plan.TargetDurationSeconds))
            {
                return new(plan.Weight, "Оставляем длительность: условия повышения пока не выполнены.");
            }
            if (plan.TargetDurationSeconds > int.MaxValue - plan.DurationStep)
            {
                return new(plan.Weight, "Следующая длительность выходит за допустимый диапазон.", true);
            }
            return new(plan.Weight, "Увеличиваем длительность на установленный шаг.", DurationSeconds: plan.TargetDurationSeconds + plan.DurationStep);
        }
        if (plan.TargetDistance is not > 0 || plan.DistanceStep <= 0 || working.Any(s => !s.Distance.HasValue))
        {
            return new(plan.Weight, "Недостаточно данных о дистанции.");
        }
        if (working.Any(s => s.Distance < plan.TargetDistance))
        {
            return new(plan.Weight, "Оставляем дистанцию: условия повышения пока не выполнены.");
        }
        return new(plan.Weight, "Увеличиваем дистанцию на установленный шаг.", Distance: plan.TargetDistance + plan.DistanceStep);
    }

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

    private static bool TryGetCleanDoubleAttempt(
        WorkoutDocument workout, ExercisePlan plan, ExercisePlan currentPlan, out int reps)
    {
        reps = 0;
        if (plan.ProgressionMode != DOUBLE || plan.Weight != currentPlan.Weight ||
            plan.Sets != currentPlan.Sets || !plan.IncreaseAllowed)
        {
            return false;
        }
        List<SetInput> working = WorkingSets(workout, plan);
        List<SetInput> planned = working.Take(plan.Sets).ToList();
        if (planned.Count < plan.Sets || planned.Any(s => s.Weight != currentPlan.Weight) ||
            working.Any(s => s.Pain || s.TechniqueIssue))
        {
            return false;
        }
        reps = planned.Sum(s => s.Reps);
        return true;
    }

    private static (Recommendation Recommendation, ExerciseProgress Next) Next(
        PoolExercise exercise, ExerciseProgress progress, string reason, bool requiresReview = false)
    {
        ExercisePlan target = Resolve(exercise, progress);
        return (new Recommendation(target.Weight, reason, requiresReview, Reps: target.MinReps, Sets: target.Sets), progress);
    }
}
