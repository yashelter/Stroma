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
        Assert.Equal(62.5m, rec.Weight);
        Assert.Equal(12, rec.Reps);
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
    }

    [Fact]
    public void DurationAndDistanceKeepTheirOwnTargets()
    {
        PoolExercise timed = new("plank", "Планка", 1, 0, 1, null, Mode: TrainingProgression.DURATION, DurationSeconds: 30);
        PoolExercise distance = new("swim", "Плавание", 1, 0, 1, null, Mode: TrainingProgression.DISTANCE, Distance: 100);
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
    public void LegacySetIgnoresRetiredFieldAndRetainsOtherValues()
    {
        SetInput? set = JsonSerializer.Deserialize<SetInput>("""
            {"Weight":40,"Reps":10,"Rir":2,"Warmup":false,"Pain":true,"TechniqueIssue":false}
            """);
        Assert.NotNull(set);
        Assert.Equal(40m, set.Weight);
        Assert.Equal(10, set.Reps);
        Assert.True(set.Pain);
        Assert.DoesNotContain("Rir", JsonSerializer.Serialize(set));
    }

    private static WorkoutDocument Session(ExercisePlan plan, int day, params int[] reps)
    {
        DateTimeOffset start = DateTimeOffset.UnixEpoch.AddDays(day);
        return new WorkoutDocument(Guid.NewGuid(), Guid.Empty, 0, new WorkoutPlan(Guid.NewGuid(), "A", [plan]),
            start, start.AddHours(1), reps.Select(n => new SetInput(Guid.NewGuid(), plan.Id, plan.Weight, n, false, false, false)).ToList(), 1);
    }
}
