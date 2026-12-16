using System.Text.Json;
using Stroma.Core;

namespace Stroma.Tests;

public sealed class TrainingLibraryTests
{
    private static readonly PoolExercise PRESS = new("press", "Жим", 2, 60m, 2.5m, [12, 10, 8, 6]);

    [Fact]
    public void ConfirmedStagesIncreaseWeightAndRestartAbovePreviousStart()
    {
        ExerciseProgress progress = new();
        List<WorkoutDocument> history = new();
        decimal[] weights = [60m, 62.5m, 65m, 67.5m];
        int[] reps = [12, 10, 8, 6];
        for (int i = 0; i < weights.Length; i++)
        {
            ExercisePlan target = TrainingProgression.Resolve(PRESS, progress);
            Assert.Equal(weights[i], target.Weight);
            Assert.Equal(reps[i], target.MinReps);
            WorkoutDocument workout = Session(target, i, reps[i], reps[i]);
            history.Add(workout);
            ExerciseProgress next = Assert.IsType<ExerciseProgress>(TrainingProgression.Recommend(PRESS, progress, workout, target, history).Next);
            Assert.Null(TrainingProgression.Recommend(PRESS, next, workout, target, history).Next);
            progress = next;
        }

        ExercisePlan nextCycle = TrainingProgression.Resolve(PRESS, progress);
        Assert.Equal(2, nextCycle.ExerciseCycle);
        Assert.Equal(62.5m, nextCycle.Weight);
        Assert.Equal(12, nextCycle.MinReps);
    }

    [Fact]
    public void StageSetTargetsControlCompletionAndMatchPreviewAcrossCycleBoundary()
    {
        PoolExercise exercise = PRESS with { RepsByStage = [12, 8], SetsByStage = [1, 3] };
        ExerciseProgress initial = new(Cycle: 3, CycleStart: 70m);
        ExercisePlan first = TrainingProgression.Resolve(exercise, initial);
        Assert.Equal(1, first.Sets);
        ExercisePlan preview = TrainingProgression.NextCycleTarget(exercise, initial);
        Assert.Equal(3, preview.Sets);
        Assert.Equal(8, preview.MinReps);
        Assert.Equal(72.5m, preview.Weight);
        Assert.Equal(2, preview.ExerciseStage);
        (Recommendation rec, ExerciseProgress? advanced) = TrainingProgression.Recommend(
            exercise, initial, Session(first, 1, 12), first, []);
        Assert.NotNull(advanced);
        Assert.Equal(preview.Sets, rec.Sets);
        Assert.Equal(preview.MinReps, rec.Reps);
        Assert.Equal(preview.Weight, rec.Weight);
        ExercisePlan peak = TrainingProgression.Resolve(exercise, advanced);
        Assert.Equal(preview with { Id = peak.Id }, peak);
        Assert.Null(TrainingProgression.Recommend(exercise, advanced, Session(peak, 2, 8, 8), peak, []).Next);

        ExercisePlan restart = TrainingProgression.NextCycleTarget(exercise, advanced);
        Assert.Equal(4, restart.ExerciseCycle);
        Assert.Equal(1, restart.ExerciseStage);
        Assert.Equal(1, restart.Sets);
        Assert.Equal(12, restart.MinReps);
        Assert.Equal(72.5m, restart.Weight);
        (Recommendation nextCycle, ExerciseProgress? wrapped) = TrainingProgression.Recommend(
            exercise, advanced, Session(peak, 3, 8, 8, 8), peak, []);
        Assert.NotNull(wrapped);
        Assert.Equal(1, nextCycle.Sets);
        Assert.Equal(2, wrapped.Revision);
        ExercisePlan target = TrainingProgression.Resolve(exercise, wrapped);
        Assert.Equal(restart with { Id = target.Id }, target);
    }

    [Fact]
    public void StageImportComparesEffectiveSetsAndPreservesLegacyProgress()
    {
        ExerciseProgress progress = new(Stage: 1, Revision: 5);
        TrainingLibrary library = new([PRESS], [], new() { [PRESS.Key] = progress });
        PoolExercise uniform = PRESS with { SetsByStage = [2, 2, 2, 2] };
        Assert.True(TrainingImport.SameSettings(PRESS, uniform));
        Assert.True(TrainingImport.SameSettings(uniform, PRESS));
        Assert.Equal(2, TrainingProgression.Resolve(PRESS, progress).Sets);
        Assert.Equal(progress, TrainingImport.MergeExercises([uniform], library).Library?.ProgressFor(PRESS.Key));
        const string JSON = """
            {"exercises":[{"key":"press","name":"Жим","sets":2,"startWeight":60,"step":2.5,"repsByStage":[12,10,8,6],"setsByStage":[2,3,4,5]}]}
            """;
        Assert.Null(TrainingImport.Parse(JSON, library, true).Library);
        TrainingLibrary? reset = TrainingImport.Parse(JSON, library, true, resetChanged: true).Library;
        Assert.NotNull(reset);
        Assert.Equal(new ExerciseProgress(Revision: 6), reset.ProgressFor(PRESS.Key));
        Assert.Equal([2, 3, 4, 5], Assert.Single(reset.Exercises).SetsByStage);
        Assert.Equal(reset.Progress, TrainingImport.Parse(JSON, reset, true).Library?.Progress);
    }

    [Fact]
    public void StageSetsRequireCycleAndOnePositiveCountPerStage()
    {
        PoolExercise[] invalid =
        [
            PRESS with { SetsByStage = [] },
            PRESS with { SetsByStage = [1, 2] },
            PRESS with { SetsByStage = [1, 2, 3, 4, 5] },
            PRESS with { SetsByStage = [1, 2, 0, 3] },
            PRESS with { SetsByStage = [1, 2, -1, 3] },
            PRESS with { Mode = TrainingProgression.MANUAL, RepsByStage = [10], SetsByStage = [1] }
        ];
        foreach (PoolExercise item in invalid)
        {
            Assert.Null(TrainingImport.MergeExercises([item], TrainingLibrary.Empty).Library);
        }
    }

    [Fact]
    public void TwoMissesAcrossDifferentSessionsRecommendRestartAtSameStart()
    {
        ExerciseProgress progress = new(Stage: 2, CycleStart: 62.5m);
        ExercisePlan first = TrainingProgression.Resolve(PRESS, progress);
        ExercisePlan second = TrainingProgression.Resolve(PRESS, progress);
        WorkoutDocument miss = Session(first, 1, 8, 7);
        WorkoutDocument skipped = Session(first, 2) with { SkippedExerciseIds = [first.Id] };
        WorkoutDocument secondMiss = Session(second, 3, 7, 8);

        Assert.Null(TrainingProgression.Recommend(PRESS, progress, miss, first, [miss]).Next);
        Assert.Null(TrainingProgression.Recommend(PRESS, progress, miss, first, [miss, secondMiss]).Next);
        (Recommendation rec, ExerciseProgress? next) = TrainingProgression.Recommend(PRESS, progress, secondMiss, second, [miss, skipped, secondMiss]);
        Assert.True(rec.RequiresReview);
        Assert.Equal(62.5m, rec.Weight);
        Assert.Equal(12, rec.Reps);
        Assert.Equal(2, rec.Sets);
        Assert.Equal(0, next?.Stage);
        Assert.Equal(1, next?.Cycle);
    }

    [Fact]
    public void IncompleteOrUnsafeWorkDoesNotAdvanceAndInterruptsMisses()
    {
        ExerciseProgress progress = new();
        ExercisePlan first = TrainingProgression.Resolve(PRESS, progress);
        ExercisePlan second = TrainingProgression.Resolve(PRESS, progress);
        WorkoutDocument miss = Session(first, 1, 12, 11);
        WorkoutDocument incomplete = Session(first, 2, 12, 12);
        incomplete.Sets[0] = incomplete.Sets[0] with { Warmup = true };
        WorkoutDocument repeat = Session(second, 3, 11, 12);
        Assert.Null(TrainingProgression.Recommend(PRESS, progress, incomplete, first, [miss]).Next);
        Assert.Null(TrainingProgression.Recommend(PRESS, progress, repeat, second, [miss, incomplete]).Next);

        WorkoutDocument unsafeWorkout = Session(second, 4, 12, 12);
        unsafeWorkout.Sets[0] = unsafeWorkout.Sets[0] with { Pain = true };
        Assert.True(TrainingProgression.Recommend(PRESS, progress, unsafeWorkout, second, []).Recommendation.RequiresReview);

        ExercisePlan adapted = second with { Sets = 1, IncreaseAllowed = false };
        Assert.Null(TrainingProgression.Recommend(PRESS, progress, Session(adapted, 5, 12), adapted, []).Next);
    }

    [Fact]
    public void WarmupAndExtraWorkDoNotChangeTheOutcomeOfPlannedSets()
    {
        ExerciseProgress progress = new();
        ExercisePlan plan = TrainingProgression.Resolve(PRESS, progress);
        WorkoutDocument workout = Session(plan, 1, 5, 12, 12, 5);
        workout.Sets[0] = workout.Sets[0] with { Weight = 40m, Warmup = true };
        workout.Sets[3] = workout.Sets[3] with { Weight = 40m };

        Assert.Equal(62.5m, TrainingProgression.Recommend(PRESS, progress, workout, plan, []).Recommendation.Weight);
        workout.Sets[0] = workout.Sets[0] with { Pain = true };
        (Recommendation review, ExerciseProgress? next) = TrainingProgression.Recommend(PRESS, progress, workout, plan, []);
        Assert.True(review.RequiresReview);
        Assert.Null(next);
    }

    [Fact]
    public void DurationAndDistanceKeepTheirOwnTargets()
    {
        PoolExercise timed = new("plank", "Планка", 1, 0, 1, null, Mode: TrainingProgression.DURATION, DurationSeconds: 30);
        PoolExercise distance = new("carry", "Переноска веса", 1, 0, 1, null, Mode: TrainingProgression.DISTANCE, Distance: 100);
        ExerciseProgress progress = new();
        ExercisePlan timeTarget = TrainingProgression.Resolve(timed, progress);
        ExercisePlan distanceTarget = TrainingProgression.Resolve(distance, progress);
        WorkoutDocument timedWorkout = Session(timeTarget, 1, 0);
        WorkoutDocument distanceWorkout = Session(distanceTarget, 2, 0);
        timedWorkout.Sets[0] = timedWorkout.Sets[0] with { DurationSeconds = 30 };
        distanceWorkout.Sets[0] = distanceWorkout.Sets[0] with { Distance = 100 };

        Assert.Equal(35, TrainingProgression.Recommend(timed, progress, timedWorkout, timeTarget, []).Next?.DurationSeconds);
        Assert.Equal(200, TrainingProgression.Recommend(distance, progress, distanceWorkout, distanceTarget, []).Next?.Distance);
    }

    [Fact]
    public void ImportsResolveKeysIndependentlyAndPreserveProgressOnReimport()
    {
        TrainingLibrary? library = TrainingImport.Parse("""
            {"exercises":[{"key":" Press ","name":"Жим","sets":2,"startWeight":60,"step":2.5,"repsByStage":[12,10,8,6]}]}
            """, TrainingLibrary.Empty, exercises: true).Library;
        Assert.NotNull(library);
        Assert.Equal("press", Assert.Single(library.Exercises).Key);
        Assert.Equal(TrainingProgression.CYCLE, library.Exercises[0].Mode);
        ExerciseProgress progress = new(Revision: 3, Stage: 1);
        library.Progress.Add("press", progress);
        TrainingLibrary? renamed = TrainingImport.MergeExercises([library.Exercises[0] with { Name = "Жим лёжа" }], library).Library;
        Assert.NotNull(renamed);
        Assert.Equal(progress, renamed.ProgressFor("press"));
        Assert.Null(TrainingImport.MergeExercises([PRESS with { Step = 5m }], renamed).Library);
        Assert.Equal(4, TrainingImport.MergeExercises([PRESS with { Step = 5m }], renamed, resetChanged: true).Library?.ProgressFor("press").Revision);

        string templates = """
            {"workouts":[{"id":"7f8e71bc-0800-4087-af25-58e634cfe16c","name":"A","exerciseKeys":["Press"]}]}
            """;
        Assert.Null(TrainingImport.Parse(templates, TrainingLibrary.Empty, exercises: false).Library);
        TrainingLibrary? combined = TrainingImport.Parse(templates, renamed, exercises: false).Library;
        Assert.NotNull(combined);
        Assert.Equal("press", Assert.Single(Assert.Single(combined.Workouts).ExerciseKeys));
        Assert.Equal(progress, combined.ProgressFor("press"));
        Assert.Null(TrainingImport.MergeWorkouts([combined.Workouts[0] with { ExerciseKeys = ["press", "Press"] }], combined).Library);
    }

    [Fact]
    public void MigrationKeepsDifferentLoadsForSharedLegacySlotsAndResolvesTheirHistory()
    {
        ExercisePlan heavy = new(Guid.NewGuid(), "Жим", 3, 6, 8, 60m, 2.5m, 120, CanonicalKey: "press");
        ExercisePlan light = heavy with { Id = Guid.NewGuid(), Weight = 45m, MinReps = 10, MaxReps = 15 };
        WorkoutDocument first = Session(heavy, 1, 8);
        WorkoutDocument second = Session(light, 2, 15);
        ProgramDocument old = new(Guid.NewGuid(), "Программа", 1, [first.Plan, second.Plan]);

        TrainingLibrary migrated = TrainingMigration.FromProgram(old);

        Assert.Equal(2, migrated.Exercises.Count);
        string firstKey = TrainingMigration.HistoryKey(first, heavy, migrated.LegacyKeys);
        string secondKey = TrainingMigration.HistoryKey(second, light, migrated.LegacyKeys);
        Assert.NotEqual(firstKey, secondKey);
        Assert.Equal(60m, migrated.Exercises.Find(e => e.Key == firstKey)?.StartWeight);
        Assert.Equal(45m, migrated.Exercises.Find(e => e.Key == secondKey)?.StartWeight);
        Assert.Equal(firstKey, Assert.Single(migrated.Workouts[0].ExerciseKeys));
        Assert.Equal(secondKey, Assert.Single(migrated.Workouts[1].ExerciseKeys));
    }

    [Fact]
    public void MigrationReservesExistingKeysWhenSplittingAlternates()
    {
        ExercisePlan primary = new(Guid.NewGuid(), "Бицепс", 3, 6, 8, 10m, 1m, 60,
            CanonicalKey: "arms", AlternateWithName: "Трицепс");
        ExercisePlan separate = primary with { Id = Guid.NewGuid(), Name = "Трицепс на блоке", CanonicalKey = "arms:трицепс", AlternateWithName = null };
        ProgramDocument old = new(Guid.NewGuid(), "Тренировки", 1, [new WorkoutPlan(Guid.NewGuid(), "А", [primary, separate])]);
        TrainingLibrary migrated = TrainingMigration.FromProgram(old);
        ExercisePlan alternate = primary with { Name = "Трицепс" };
        string key = TrainingMigration.HistoryKey(Session(alternate, 1, 8), alternate, migrated.LegacyKeys);

        Assert.Equal(3, migrated.Exercises.Count);
        Assert.NotEqual("arms:трицепс", key);
        Assert.Equal("Трицепс", migrated.Exercises.Find(e => e.Key == key)?.Name);
        Assert.Equal("Трицепс на блоке", migrated.Exercises.Find(e => e.Key == "arms:трицепс")?.Name);
    }

    [Fact]
    public void SetDeserializesOptionalRirAndDefaultsToNullWhenMissing()
    {
        SetInput? withRir = JsonSerializer.Deserialize<SetInput>("""
            {"Weight":40,"Reps":10,"Rir":2,"Warmup":false,"Pain":true,"TechniqueIssue":false}
            """);
        Assert.NotNull(withRir);
        Assert.Equal(40m, withRir.Weight);
        Assert.Equal(10, withRir.Reps);
        Assert.True(withRir.Pain);
        Assert.Equal(2, withRir.Rir);

        SetInput? withoutRir = JsonSerializer.Deserialize<SetInput>("""
            {"Weight":40,"Reps":10,"Warmup":false,"Pain":false,"TechniqueIssue":false}
            """);
        Assert.NotNull(withoutRir);
        Assert.Null(withoutRir.Rir);
    }

    [Fact]
    public void DoubleProgressionGrowsRepsThenIncreasesWeightAndDetectsStagnation()
    {
        PoolExercise curl = new("curl", "Бицепс", 3, 20m, 2.5m, Mode: TrainingProgression.DOUBLE, MinReps: 8, MaxReps: 12);
        ExerciseProgress progress = new();

        ExercisePlan firstPlan = TrainingProgression.Resolve(curl, progress);
        Assert.Equal(20m, firstPlan.Weight);
        Assert.Equal(8, firstPlan.MinReps);
        Assert.Equal(12, firstPlan.MaxReps);
        Assert.Null(firstPlan.ExerciseCycle);
        Assert.Null(firstPlan.ExerciseStage);

        // 1. First session: 8, 8, 8 (sum 24) -> keep weight
        WorkoutDocument w1 = Session(firstPlan, 1, 8, 8, 8);
        (Recommendation rec1, ExerciseProgress? next1) = TrainingProgression.Recommend(curl, progress, w1, firstPlan, [w1]);
        Assert.Null(next1);
        Assert.Equal(20m, rec1.Weight);
        Assert.False(rec1.IsStagnating);

        // 2. Second session: 9, 9, 8 (sum 26, +2 reps) -> keep weight with delta in reason
        WorkoutDocument w2 = Session(firstPlan, 2, 9, 9, 8);
        (Recommendation rec2, ExerciseProgress? next2) = TrainingProgression.Recommend(curl, progress, w2, firstPlan, [w1, w2]);
        Assert.Null(next2);
        Assert.Equal(20m, rec2.Weight);
        Assert.False(rec2.IsStagnating);
        Assert.Contains("+2", rec2.Reason);

        // 3. Third session: 9, 9, 8 again (first repeat without growth) -> calm hint, NOT stagnating yet
        WorkoutDocument w3 = Session(firstPlan, 3, 9, 9, 8);
        (Recommendation rec3, ExerciseProgress? next3) = TrainingProgression.Recommend(curl, progress, w3, firstPlan, [w1, w2, w3]);
        Assert.Null(next3);
        Assert.Equal(20m, rec3.Weight);
        Assert.False(rec3.IsStagnating);
        Assert.Contains("Без прибавки", rec3.Reason);

        // 4. Fourth session: 9, 9, 8 again (2 sessions in a row without rep growth) -> stagnation flag
        WorkoutDocument w4 = Session(firstPlan, 4, 9, 9, 8);
        (Recommendation rec4, ExerciseProgress? next4) = TrainingProgression.Recommend(curl, progress, w4, firstPlan, [w1, w2, w3, w4]);
        Assert.Null(next4);
        Assert.Equal(20m, rec4.Weight);
        Assert.True(rec4.IsStagnating);

        // 5. Incomplete top range (12, 12, 11) -> does NOT raise weight
        WorkoutDocument w5 = Session(firstPlan, 5, 12, 12, 11);
        (Recommendation rec5, ExerciseProgress? next5) = TrainingProgression.Recommend(curl, progress, w5, firstPlan, [w1, w2, w3, w4, w5]);
        Assert.Null(next5);
        Assert.Equal(20m, rec5.Weight);
        Assert.False(rec5.IsStagnating);

        // 6. All working sets >= MaxReps (ignoring warmup) -> +Step and reset to MinReps
        WorkoutDocument w6 = Session(firstPlan, 6, 6, 12, 12, 12);
        w6.Sets[0] = w6.Sets[0] with { Weight = 10m, Warmup = true };
        (Recommendation rec6, ExerciseProgress? next6) = TrainingProgression.Recommend(curl, progress, w6, firstPlan, [w1, w2, w3, w4, w5, w6]);
        Assert.NotNull(next6);
        Assert.Equal(22.5m, rec6.Weight);
        Assert.Equal(8, rec6.Reps);
        Assert.Equal(22.5m, next6.WorkingWeight);

        ExercisePlan bumpedPlan = TrainingProgression.Resolve(curl, next6);
        Assert.Equal(22.5m, bumpedPlan.Weight);
        Assert.Equal(8, bumpedPlan.MinReps);
        Assert.Equal(12, bumpedPlan.MaxReps);
    }

    [Fact]
    public void DoubleProgressionImportValidatesRepBoundsAndPreservesProgressOnRename()
    {
        TrainingLibrary? invalid = TrainingImport.Parse("""
            {"exercises":[{"key":"curl","name":"Бицепс","sets":3,"startWeight":20,"step":2.5,"mode":"double","minReps":12,"maxReps":8}]}
            """, TrainingLibrary.Empty, exercises: true).Library;
        Assert.Null(invalid);

        TrainingLibrary? valid = TrainingImport.Parse("""
            {"exercises":[{"key":"curl","name":"Бицепс","sets":3,"startWeight":20,"step":2.5,"mode":"double","minReps":8,"maxReps":12}]}
            """, TrainingLibrary.Empty, exercises: true).Library;
        Assert.NotNull(valid);
        PoolExercise curl = Assert.Single(valid.Exercises);
        Assert.Equal(TrainingProgression.DOUBLE, curl.Mode);
        Assert.Equal(8, curl.MinReps);
        Assert.Equal(12, curl.MaxReps);

        ExerciseProgress progress = new(Revision: 2, WorkingWeight: 22.5m);
        valid.Progress["curl"] = progress;
        TrainingLibrary? renamed = TrainingImport.MergeExercises([curl with { Name = "Подъём на бицепс" }], valid).Library;
        Assert.NotNull(renamed);
        Assert.Equal(progress, renamed.ProgressFor("curl"));
        Assert.Null(TrainingImport.MergeExercises([curl with { MaxReps = 15 }], renamed).Library);
    }

    [Fact]
    public void FindPreviousAttemptIgnoresDeloadWorkoutsByDefault()
    {
        PoolExercise press = new("press", "Жим", 3, 60m, 2.5m, Mode: TrainingProgression.DOUBLE, MinReps: 8, MaxReps: 12);
        ExercisePlan workingPlan = TrainingProgression.Resolve(press, new ExerciseProgress());
        ExercisePlan deloadPlan = MesocycleEngine.Apply(workingPlan, new MesocycleState(IsDeloadWeek: true));

        WorkoutDocument working1 = Session(workingPlan, 1, 9, 9, 9);
        WorkoutDocument working2 = Session(workingPlan, 2, 9, 9, 9);
        WorkoutDocument deload = Session(deloadPlan, 3, 9, 9) with { IsDeload = true };
        WorkoutDocument current = Session(workingPlan, 4, 9, 9, 9);

        (WorkoutDocument Workout, ExercisePlan Plan)? prev =
            TrainingProgression.FindPreviousAttempt([working1, working2, deload, current], press.Key, current);
        Assert.NotNull(prev);
        Assert.Equal(working2.Id, prev.Value.Workout.Id);

        (WorkoutDocument Workout, ExercisePlan Plan)? prevIncludingDeload =
            TrainingProgression.FindPreviousAttempt([working1, working2, deload, current], press.Key, current, ignoreDeload: false);
        Assert.NotNull(prevIncludingDeload);
        Assert.Equal(deload.Id, prevIncludingDeload.Value.Workout.Id);

        // Deload session gets explicit deload reason
        Recommendation deloadRec = TrainingProgression.Recommend(press, new ExerciseProgress(), deload, deloadPlan, [working1, working2, deload]).Recommendation;
        Assert.Contains("Разгрузочная неделя (делоуд)", deloadRec.Reason);

        // Stagnation check ignores deload and compares current -> working2 -> working1
        Recommendation rec = TrainingProgression.Recommend(press, new ExerciseProgress(), current, workingPlan, [working1, working2, deload, current]).Recommendation;
        Assert.True(rec.IsStagnating);
    }

    private static WorkoutDocument Session(ExercisePlan plan, int day, params int[] reps)
    {
        DateTimeOffset start = DateTimeOffset.UnixEpoch.AddDays(day);
        return new WorkoutDocument(Guid.NewGuid(), Guid.Empty, 0, new WorkoutPlan(Guid.NewGuid(), "A", [plan]),
            start, start.AddHours(1), reps.Select(n => new SetInput(Guid.NewGuid(), plan.Id, plan.Weight, n, false, false, false)).ToList(), 1);
    }

    [Fact]
    public void StarterWeightsAndUnusedSettingsCanBeEditedWithoutReset()
    {
        TrainingLibrary library = TrainingMigration.FromProgram(StarterProgram.Create());
        PoolExercise press = library.Exercises.Single(e => e.Key == "bench_press");
        Assert.Equal(TrainingProgression.DOUBLE, press.Mode);
        Assert.Equal(8, press.MinReps);
        Assert.Equal(12, press.MaxReps);
        Assert.DoesNotContain(library.Exercises, e => e.Key.StartsWith("swimming:"));
        Assert.DoesNotContain(library.Workouts, w => w.Name == "Плавание");
        Assert.DoesNotContain(ExerciseCatalog.BuiltIn, e => e.Category == "Кардио");
        Assert.Equal("time", library.Exercises.Single(e => e.Key == "plank").LoadUnit);
        PoolExercise updated = press with { StartWeight = 60 };
        Assert.False(TrainingImport.NeedsReset(library, updated));
        TrainingLibrary? result = TrainingImport.MergeExercises([updated], library).Library;
        Assert.NotNull(result);
        Assert.NotNull(TrainingImport.MergeExercises([updated with { Sets = 5 }], result).Library);
        result.Progress[updated.Key] = new(WorkingWeight: 65);
        Assert.True(TrainingImport.NeedsReset(result, updated with { Sets = 5 }));
    }

    [Fact]
    public void MarkdownTakesPriorityOverSurroundingBracesAndInvalidBlocks()
    {
        string input = """
            Пример {}
            ```json
            {broken}
            ```
            ```json
            {"exercises":[{"key":"curl","name":"Бицепс","sets":3,"mode":"manual","step":0,"repsByStage":[10]}]}
            ```
            {}
            """;
        TrainingLibrary? parsed = TrainingImport.Parse(input, TrainingLibrary.Empty, true).Library;
        Assert.NotNull(parsed);
        Assert.Equal("curl", Assert.Single(parsed.Exercises).Key);
    }

    [Fact]
    public void NonWeightModesDoNotRequireWeightStep()
    {
        PoolExercise timed = new("plank", "Планка", 1, Step: 0, Mode: TrainingProgression.DURATION, DurationSeconds: 30);
        PoolExercise distance = new("carry", "Переноска веса", 1, Step: 0, Mode: TrainingProgression.DISTANCE, Distance: 100);
        PoolExercise manual = new("pull", "Подтягивания", 1, Step: 0, Mode: TrainingProgression.MANUAL, RepsByStage: [10]);
        Assert.Empty(TrainingImport.MergeExercises([timed, distance, manual], TrainingLibrary.Empty).Errors);
        Assert.Null(TrainingImport.MergeExercises([manual with { RepsByStage = [] }], TrainingLibrary.Empty).Library);
    }
}
