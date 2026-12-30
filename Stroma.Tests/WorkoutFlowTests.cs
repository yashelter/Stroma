using Microsoft.Data.Sqlite;
using Stroma.App.Services;
using Stroma.Core;

namespace Stroma.Tests;

public sealed partial class WorkoutFlowTests : IDisposable
{
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"stroma-workout-{Guid.NewGuid():N}.db");
    private readonly InactivePlatform _platform = new();

    [Fact]
    public void TemplateSelectionCreatesIndependentDraftAndClearsOneTimeChanges()
    {
        using SportAppState state = new(new SqliteSportRepository(_dbPath), _platform, _platform);
        WorkoutTemplate template = new(Guid.NewGuid(), "Верх тела", ["press", "row"]);
        state.TodayTargets["press"] = new SessionTarget(40m, 2, 8);
        state.Section = "Шаблоны";
        state.SelectTodayTemplate(template);
        Assert.Equal("Сегодня", state.Section);
        Assert.Equal(template.Id, state.TodayDraftTemplateId);
        Assert.Equal(template.Name, state.TodayDraftName);
        Assert.Empty(state.TodayTargets);
        state.TodayDraftKeys.Reverse();
        Assert.Equal("press", template.ExerciseKeys[0]);
        state.SelectTodayTemplate(null);
        Assert.Empty(state.TodayDraftKeys);
        Assert.Null(state.TodayDraftTemplateId);
    }

    [Fact]
    public async Task SessionTargetSurvivesReopeningWithoutChangingNextWorkout()
    {
        using SportAppState state = new(new SqliteSportRepository(_dbPath), _platform, _platform);
        await state.InitializeAsync();
        PoolExercise press = new("press", "Жим", 3, 60m, 2.5m, [12, 10]);
        Assert.True(await state.SaveTrainingAsync(state.Training with { Exercises = [press] }));
        state.TodayTargets[press.Key] = new SessionTarget(55m, 1, 8);
        Assert.Null(await state.StartWorkoutAsync("Сегодня", [press.Key]));
        Assert.Empty(state.TodayTargets);
        using SportAppState reopened = new(new SqliteSportRepository(_dbPath), _platform, _platform);
        await reopened.InitializeAsync();
        ExercisePlan plan = Assert.Single(reopened.ActiveWorkout!.Plan.Exercises);
        Assert.True(plan.SessionOnly);
        Assert.Equal((55m, 1, 8), (plan.Weight, plan.Sets, plan.MinReps));
        Assert.True(await reopened.SaveSetAsync(new SetInput(Guid.NewGuid(), plan.Id, 55m, 8, false, false, false)));
        await reopened.CompleteActiveWorkoutAsync();
        Assert.Null(reopened.Recommend(reopened.LastCompleted!, plan).Next);
        Assert.Null(await reopened.StartWorkoutAsync("Снова", [press.Key]));
        ExercisePlan next = Assert.Single(reopened.ActiveWorkout!.Plan.Exercises);
        Assert.False(next.SessionOnly);
        Assert.Equal((60m, 3, 12), (next.Weight, next.Sets, next.MinReps));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TemplateAndFreeWorkoutUseTheSameConfirmedTarget(bool templateFirst)
    {
        SportAppState state = new(new SqliteSportRepository(_dbPath), _platform, _platform);
        await state.InitializeAsync();
        await state.SaveProfileAsync(state.Profile with { AutoApplyRecommendations = false });
        PoolExercise press = new("press", "Жим", 1, 60m, 2.5m, [12, 10]);
        PoolExercise row = new("row", "Тяга", 1, 40m, 2.5m, [12, 10]);
        TrainingLibrary pool = Assert.IsType<TrainingLibrary>(TrainingImport.MergeExercises([press, row], state.Training).Library);
        Assert.True(await state.SaveTrainingAsync(pool));
        WorkoutTemplate template = new(Guid.NewGuid(), "Шаблон", [press.Key, row.Key]);
        TrainingLibrary withTemplate = Assert.IsType<TrainingLibrary>(TrainingImport.MergeWorkouts([template], state.Training).Library);
        Assert.True(await state.SaveTrainingAsync(withTemplate));

        string[] selected = [press.Key];
        Assert.Null(await state.StartWorkoutAsync("Первое занятие", selected, templateFirst ? template : null));
        WorkoutDocument first = Assert.IsType<WorkoutDocument>(state.ActiveWorkout);
        ExercisePlan firstPlan = Assert.Single(first.Plan.Exercises);
        Assert.Equal(60m, firstPlan.Weight);
        Assert.Equal(12, firstPlan.MinReps);
        Assert.Equal(2, Assert.Single(state.Training.Workouts).ExerciseKeys.Count);
        Assert.True(await state.SaveSetAsync(new SetInput(Guid.NewGuid(), firstPlan.Id, 60m, 12, false, false, false)));

        SportAppState reopened = new(new SqliteSportRepository(_dbPath), _platform, _platform);
        await reopened.InitializeAsync();
        Assert.False(reopened.Profile.AutoApplyRecommendations);
        Assert.Equal(first.Id, reopened.ActiveWorkout?.Id);
        Assert.Single(reopened.ActiveWorkout!.Sets);
        await reopened.CompleteActiveWorkoutAsync();
        WorkoutDocument completed = Assert.IsType<WorkoutDocument>(reopened.LastCompleted);
        Assert.False(await reopened.ImportJsonBackupAsync("""{"exercises":[{"key":"press","name":"Жим"}]}"""));
        Assert.Single(await new SqliteSportRepository(_dbPath).GetWorkoutHistoryAsync());
        ExerciseProgress next = Assert.IsType<ExerciseProgress>(reopened.Recommend(completed, firstPlan).Next);
        Assert.Equal(60m, TrainingProgression.Resolve(press, reopened.Training.ProgressFor(press.Key)).Weight);
        Assert.True(await reopened.ApplyRecommendationAsync(completed.Id, firstPlan.Id, next));
        Assert.False(await reopened.ApplyRecommendationAsync(completed.Id, firstPlan.Id, next));
        Assert.Contains(firstPlan.Id, reopened.LastCompleted!.AcceptedExerciseIds!);
        await reopened.ReloadAllAsync();
        WorkoutDocument saved = Assert.Single(reopened.History);
        Assert.Equal(firstPlan.Id, Assert.Single(saved.AcceptedExerciseIds!));
        Assert.False(saved.AcceptedRecommendations![firstPlan.Id].AppliedAutomatically);
        Assert.Null(reopened.Recommend(saved, firstPlan).Next);

        Assert.Null(await reopened.StartWorkoutAsync("Следующее занятие", selected, templateFirst ? null : template));
        ExercisePlan secondPlan = Assert.Single(reopened.ActiveWorkout!.Plan.Exercises);
        Assert.NotEqual(firstPlan.Id, secondPlan.Id);
        Assert.Equal(firstPlan.CanonicalKey, secondPlan.CanonicalKey);
        Assert.Equal(62.5m, secondPlan.Weight);
        Assert.Equal(10, secondPlan.MinReps);
        Assert.Equal(0, reopened.Training.ProgressFor(row.Key).Revision);
    }

    [Fact]
    public async Task MesocycleDoubleProgressionAndRirFlowThroughAppState()
    {
        SportAppState state = new(new SqliteSportRepository(_dbPath), _platform, _platform);
        await state.InitializeAsync();

        PoolExercise missingWeight = new("press", "Жим", 3, 0m, 2.5m, Mode: TrainingProgression.DOUBLE, MinReps: 6, MaxReps: 8);
        Assert.True(SportAppState.NeedsStartingWeight(missingWeight));

        PoolExercise press = missingWeight with { StartWeight = 70m };
        Assert.False(SportAppState.NeedsStartingWeight(press));

        TrainingLibrary pool = Assert.IsType<TrainingLibrary>(TrainingImport.MergeExercises([press], state.Training).Library);
        Assert.True(await state.SaveTrainingAsync(pool));

        // Start mesocycle (5+1)
        Assert.True(await state.StartMesocycleAsync(5));
        Assert.NotNull(state.Training.Mesocycle);
        Assert.Equal(1, state.Training.Mesocycle.Number);
        Assert.Equal(1, state.Training.Mesocycle.CurrentWeek);
        Assert.False(state.Training.Mesocycle.IsDeloadWeek);

        // Start working workout and log sets with RIR
        Assert.Null(await state.StartWorkoutAsync("Грудь", [press.Key]));
        WorkoutDocument working = Assert.IsType<WorkoutDocument>(state.ActiveWorkout);
        Assert.False(working.IsDeload);
        Assert.Equal(1, working.MesocycleNumber);
        Assert.Equal(1, working.MesocycleWeek);
        Assert.Null(working.TargetRir);

        ExercisePlan workingPlan = Assert.Single(working.Plan.Exercises);
        Assert.Equal(6, workingPlan.MinReps);
        Assert.Equal(8, workingPlan.MaxReps);
        Assert.Equal(70m, workingPlan.Weight);

        for (int i = 0; i < 3; i++)
        {
            Assert.True(await state.SaveSetAsync(new SetInput(Guid.NewGuid(), workingPlan.Id, 70m, 8, false, false, false, Rir: 2)));
        }
        await state.CompleteActiveWorkoutAsync();
        WorkoutDocument completedWorking = Assert.IsType<WorkoutDocument>(state.LastCompleted);
        Assert.All(completedWorking.Sets, s => Assert.Equal(2, s.Rir));

        Assert.Null(state.Recommend(completedWorking, workingPlan).Next);
        Assert.True(completedWorking.AcceptedRecommendations![workingPlan.Id].AppliedAutomatically);
        Assert.Equal(72.5m, state.Training.ProgressFor(press.Key).WorkingWeight);

        // Trigger early deload and start a deload workout
        Assert.True(await state.StartEarlyDeloadAsync());
        Assert.True(state.Training.Mesocycle!.IsDeloadWeek);

        Assert.Null(await state.StartWorkoutAsync("Разгрузка", [press.Key]));
        WorkoutDocument deload = Assert.IsType<WorkoutDocument>(state.ActiveWorkout);
        Assert.True(deload.IsDeload);
        Assert.Null(deload.TargetRir);

        ExercisePlan deloadPlan = Assert.Single(deload.Plan.Exercises);
        Assert.Equal(2, deloadPlan.Sets);
        Assert.Equal(57.5m, deloadPlan.Weight);
        Assert.False(deloadPlan.IncreaseAllowed);
        for (int i = 0; i < deloadPlan.Sets; i++)
        {
            Assert.True(await state.SaveSetAsync(new SetInput(Guid.NewGuid(), deloadPlan.Id, deloadPlan.Weight,
                deloadPlan.MaxReps, false, false, false)));
        }
        await state.CompleteActiveWorkoutAsync();
        Assert.Null(state.LastCompleted!.AcceptedRecommendations);
        Assert.Equal(1, state.Training.ProgressFor(press.Key).Revision);

        // Advance week out of deload -> Mesocycle 2, week 1; then disable
        Assert.True(await state.AdvanceMesocycleWeekAsync());
        Assert.Equal(2, state.Training.Mesocycle!.Number);
        Assert.Equal(1, state.Training.Mesocycle.CurrentWeek);
        Assert.False(state.Training.Mesocycle.IsDeloadWeek);

        Assert.True(await state.DisableMesocycleAsync());
        Assert.Null(state.Training.Mesocycle);
    }

    [Fact]
    public async Task CompletionAppliesEligibleGoalsOnlyOnceAndPreservesTargetSnapshotsAsync()
    {
        SqliteSportRepository repo = new(_dbPath);
        using SportAppState state = new(repo, _platform, _platform);
        await state.InitializeAsync();
        Assert.True(state.Profile.AutoApplyRecommendations);
        PoolExercise press = new("press", "Жим", 1, 60m, 2.5m, [12, 10], SetsByStage: [1, 3]);
        PoolExercise plank = new("plank", "Планка", 1, Mode: TrainingProgression.DURATION, DurationSeconds: 30, LoadUnit: "time");
        PoolExercise row = press with { Key = "row", Name = "Тяга" };
        PoolExercise squat = press with { Key = "squat", Name = "Присед" };
        PoolExercise legs = press with { Key = "legs", Name = "Жим ногами" };
        Assert.True(await state.SaveTrainingAsync(state.Training with { Exercises = [press, plank, row, squat, legs] }));
        Assert.Null(await state.StartWorkoutAsync("Тренировка", [press.Key, plank.Key, row.Key, squat.Key, legs.Key]));
        WorkoutDocument workout = state.ActiveWorkout!;
        foreach (ExercisePlan plan in workout.Plan.Exercises)
        {
            if (plan.CanonicalKey == row.Key)
            {
                Assert.True(await state.SaveSetAsync(new SetInput(Guid.NewGuid(), plan.Id, 10, 5, true, true, false)));
            }
            Assert.True(await state.SaveSetAsync(new SetInput(Guid.NewGuid(), plan.Id, plan.Weight,
                plan.MaxReps, false, false, plan.CanonicalKey == squat.Key, DurationSeconds: plan.TargetDurationSeconds)));
            if (plan.CanonicalKey == legs.Key)
            {
                Assert.True(await state.SkipOrReplaceExerciseAsync(plan.Id));
            }
        }
        int previousVersion = state.Training.Version;
        await Task.WhenAll(state.CompleteActiveWorkoutAsync(), state.CompleteActiveWorkoutAsync());
        Assert.Equal(previousVersion + 1, state.Training.Version);
        await state.ReloadAllAsync();
        WorkoutDocument saved = Assert.Single(state.History);
        Assert.Equal(2, saved.AcceptedRecommendations!.Count);
        ExercisePlan first = workout.Plan.Exercises[0];
        Recommendation target = saved.AcceptedRecommendations[first.Id];
        Assert.True(target.AppliedAutomatically);
        Assert.Equal(3, target.Sets);
        Assert.Equal(10, target.Reps);
        Assert.Equal(62.5m, target.Weight);
        Assert.Equal(35, saved.AcceptedRecommendations[workout.Plan.Exercises[1].Id].DurationSeconds);
        Assert.False(await state.ApplyRecommendationAsync(saved.Id, first.Id, state.Training.ProgressFor(press.Key)));
        Assert.Equal(2, state.Training.Progress.Count);
        Assert.Null(await state.StartWorkoutAsync("Новая", [press.Key]));
        ExercisePlan following = Assert.Single(state.ActiveWorkout!.Plan.Exercises);
        Assert.Equal(target.Sets, following.Sets);
        Assert.Equal(target.Reps, following.MinReps);
        Assert.Equal(target.Weight, following.Weight);
    }

    [Fact]
    public async Task StaleLibraryDoesNotPartiallyCommitCompletionAsync()
    {
        SqliteSportRepository repo = new(_dbPath);
        using SportAppState state = new(repo, _platform, _platform);
        await state.InitializeAsync();
        PoolExercise press = new("press", "Жим", 1, 60m, 2.5m, [12, 10]);
        Assert.True(await state.SaveTrainingAsync(state.Training with { Exercises = [press] }));
        Assert.Null(await state.StartWorkoutAsync("Жим", [press.Key]));
        ExercisePlan plan = Assert.Single(state.ActiveWorkout!.Plan.Exercises);
        Assert.True(await state.SaveSetAsync(new SetInput(Guid.NewGuid(), plan.Id, plan.Weight, 12, false, false, false)));
        Assert.True(await repo.TrySaveTrainingLibraryAsync(state.Training with { Mesocycle = new() }));
        await Assert.ThrowsAsync<InvalidOperationException>(() => state.CompleteActiveWorkoutAsync());
        Assert.NotNull(await repo.GetActiveWorkoutAsync());
        Assert.Empty((await repo.GetTrainingLibraryAsync()).Progress);
        await state.CompleteActiveWorkoutAsync();
        Assert.Equal(1, state.Training.ProgressFor(press.Key).Revision);
        Assert.NotNull(state.Training.Mesocycle);
    }

    [Fact]
    public async Task AdaptationAndTwoMissesNeverChangeStageAutomaticallyAsync()
    {
        using SportAppState state = new(new SqliteSportRepository(_dbPath), _platform, _platform);
        await state.InitializeAsync();
        PoolExercise press = new("press", "Жим", 1, 60m, 2.5m, [12, 10]);
        Assert.True(await state.SaveTrainingAsync(state.Training with
        {
            Exercises = [press], Progress = new() { [press.Key] = new ExerciseProgress(Stage: 1) }
        }));
        await state.SaveProfileAsync(state.Profile with { AdaptationWeek = 1 });
        foreach (int reps in new[] { 10, 9, 9 })
        {
            Assert.Null(await state.StartWorkoutAsync("Жим", [press.Key]));
            ExercisePlan plan = Assert.Single(state.ActiveWorkout!.Plan.Exercises);
            Assert.True(await state.SaveSetAsync(new SetInput(Guid.NewGuid(), plan.Id, plan.Weight, reps, false, false, false)));
            await state.CompleteActiveWorkoutAsync();
            Assert.Null(state.LastCompleted!.AcceptedRecommendations);
            Assert.Equal(1, state.Training.ProgressFor(press.Key).Stage);
            if (state.Profile.AdaptationWeek.HasValue)
            {
                await state.SaveProfileAsync(state.Profile with { AdaptationWeek = null });
            }
        }
        WorkoutDocument last = state.LastCompleted!;
        ExercisePlan lastPlan = Assert.Single(last.Plan.Exercises);
        (Recommendation rec, ExerciseProgress? reset) = state.Recommend(last, lastPlan);
        Assert.True(rec.RequiresReview);
        Assert.NotNull(reset);
        Assert.True(await state.ApplyRecommendationAsync(last.Id, lastPlan.Id, reset));
        Assert.Equal(0, state.Training.ProgressFor(press.Key).Stage);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReplacementUsesDeloadAtStartOfWorkoutAsync(bool deload)
    {
        using SportAppState state = new(new SqliteSportRepository(_dbPath), _platform, _platform);
        await state.InitializeAsync();
        PoolExercise press = new("press", "Жим", 4, 60m, 2.5m, [10]);
        PoolExercise row = press with { Key = "row", Name = "Тяга" };
        Assert.True(await state.SaveTrainingAsync(state.Training with { Exercises = [press, row] }));
        Assert.True(await state.StartMesocycleAsync());
        if (deload)
        {
            Assert.True(await state.StartEarlyDeloadAsync());
        }
        Assert.Null(await state.StartWorkoutAsync("Грудь", [press.Key]));
        Guid exerciseId = Assert.Single(state.ActiveWorkout!.Plan.Exercises).Id;
        Assert.True(await state.SkipOrReplaceExerciseAsync(exerciseId));
        Assert.Contains(exerciseId, state.ActiveWorkout.SkippedExerciseIds!);
        Assert.Equal(0, SportAppState.RemainingSets(state.ActiveWorkout));
        Assert.True(await state.SkipOrReplaceExerciseAsync(exerciseId));
        Assert.Empty(state.ActiveWorkout.SkippedExerciseIds!);
        Assert.True(SportAppState.RemainingSets(state.ActiveWorkout) > 0);
        Assert.True(deload ? await state.AdvanceMesocycleWeekAsync() : await state.StartEarlyDeloadAsync());
        Assert.True(await state.SkipOrReplaceExerciseAsync(exerciseId, row.Key));
        ExercisePlan replacement = Assert.Single(state.ActiveWorkout.Plan.Exercises);
        Assert.Equal(deload ? 2 : 4, replacement.Sets);
        Assert.Equal(!deload, replacement.IncreaseAllowed);
        Assert.Equal(deload, replacement.Weight < row.StartWeight);
    }

    [Fact]
    public async Task DeleteWorkoutAndDiscardActiveResetStateAsync()
    {
        SqliteSportRepository repo = new(_dbPath);
        using SportAppState state = new(repo, _platform, _platform);
        await state.InitializeAsync();
        PoolExercise press = new("press", "Жим", 4, 60m, 2.5m, [10]);
        WorkoutTemplate template = new(Guid.NewGuid(), "Грудь", [press.Key]);
        Assert.True(await state.SaveTrainingAsync(state.Training with { Exercises = [press], Workouts = [template] }));
        Assert.Null(await state.StartWorkoutAsync(template.Name, template.ExerciseKeys));
        WorkoutDocument first = state.ActiveWorkout!;
        SetInput set = new(Guid.NewGuid(), first.Plan.Exercises[0].Id, 60, 10, false, false, false);
        Assert.True(await state.SaveSetAsync(set));
        await state.DeleteSetAsync(first.Id, set.Id);
        await state.UpdateSetInWorkoutAsync(first.Id, set);
        Assert.Empty(state.ActiveWorkout!.Sets);
        await state.CompleteActiveWorkoutAsync();
        Assert.Null(await state.StartWorkoutAsync(template.Name, template.ExerciseKeys));
        Guid second = state.ActiveWorkout!.Id;
        state.ShowAllExercises = true;
        await state.DiscardActiveWorkoutAsync();
        Assert.Null(await repo.GetWorkoutByIdAsync(second));
        Assert.Null(state.ActiveWorkout);
        Assert.False(state.ShowAllExercises);
        Assert.Single(state.History);
        await state.DeleteWorkoutAsync(first.Id);
        Assert.Null(state.LastCompleted);
        Assert.Empty(state.History);
        Assert.Empty(await repo.GetWorkoutHistoryAsync());
        Assert.False(await state.DeleteExerciseAsync(press.Key, false));
        Assert.True(await state.DeleteExerciseAsync(press.Key, true));
        Assert.Empty(state.Training.Workouts);
        Assert.Empty(state.Training.Exercises);
    }

    [Fact]
    public async Task BackupRestoresProfileAndInitialMeasurementsAndStopsTimerAsync()
    {
        SqliteSportRepository repo = new(_dbPath);
        using SportAppState state = new(repo, _platform, _platform);
        await state.InitializeAsync();
        await state.SaveProfileAsync(state.Profile with { Weight = 80, Waist = 85, OnboardingCompleted = true });
        await state.CreateStarterProgramAsync();
        string json = System.Text.Json.JsonSerializer.Serialize(await repo.ExportBackupAsync());
        await state.SaveProfileAsync(state.Profile with { Weight = 90 });
        await state.DeleteMeasurementAsync(Assert.Single(state.Measurements).Id);
        PoolExercise press = new("test-press", "Жим", 2, 60m, 2.5m, [10]);
        TrainingLibrary pool = Assert.IsType<TrainingLibrary>(TrainingImport.MergeExercises([press], state.Training).Library);
        Assert.True(await state.SaveTrainingAsync(pool));
        Assert.Null(await state.StartWorkoutAsync("Силовая", [press.Key]));
        await state.CompleteActiveWorkoutAsync();
        _platform.Start(60);
        Assert.True(await state.ImportJsonBackupAsync(json));
        Assert.False(_platform.IsRunning);
        Assert.Null(state.LastCompleted);
        Assert.Empty(state.History);
        Assert.Equal(80m, state.Profile.Weight);
        Assert.Equal(85m, Assert.Single(state.Measurements).Waist);
    }

    [Fact]
    public async Task SwitchingExercisesKeepsDraftsUntilWorkoutEndsAsync()
    {
        using SportAppState state = new(new SqliteSportRepository(_dbPath), _platform, _platform);
        await state.InitializeAsync();
        PoolExercise press = new("press", "Жим", 1, 60m, 2.5m, [12, 10]);
        PoolExercise row = new("row", "Тяга", 1, 40m, 2.5m, [12, 10]);
        TrainingLibrary pool = Assert.IsType<TrainingLibrary>(TrainingImport.MergeExercises([press, row], state.Training).Library);
        Assert.True(await state.SaveTrainingAsync(pool));
        Assert.Null(await state.StartWorkoutAsync("Силовая", [press.Key, row.Key]));
        WorkoutDocument workout = Assert.IsType<WorkoutDocument>(state.ActiveWorkout);
        ExercisePlan first = workout.Plan.Exercises[0];
        ExercisePlan second = workout.Plan.Exercises[1];
        SetDraft draft = state.DraftFor(first);
        draft.Weight = 62.5m;
        draft.Reps = 9;
        state.ActiveExerciseIndex = 1;
        Assert.Equal(40m, state.DraftFor(second).Weight);
        Assert.True(await state.SaveSetAsync(new SetInput(Guid.NewGuid(), second.Id, 35m, 10, true, false, false)));
        Assert.Equal(40m, state.DraftFor(second).Weight);
        Assert.Equal(1, state.NextExerciseIndex());
        Assert.Equal(first.Sets + second.Sets, SportAppState.RemainingSets(state.ActiveWorkout!));
        Assert.True(await state.SaveSetAsync(new SetInput(Guid.NewGuid(), second.Id, 42.5m, 11, false, false, false)));
        Assert.Equal(42.5m, state.DraftFor(second).Weight);
        SetInput working = Assert.Single(state.ActiveWorkout!.Sets, s => !s.Warmup);
        await state.UpdateSetInWorkoutAsync(workout.Id, working with { Weight = 45m });
        Assert.Equal(45m, state.DraftFor(second).Weight);
        state.DraftFor(second).Reps = 8;
        await state.UpdateSetInWorkoutAsync(workout.Id, working with { Weight = 50m });
        Assert.Equal(8, state.DraftFor(second).Reps);
        state.ActiveExerciseIndex = state.NextExerciseIndex();
        Assert.Equal(0, state.ActiveExerciseIndex);
        Assert.Equal(62.5m, state.DraftFor(first).Weight);
        Assert.Equal(9, state.DraftFor(first).Reps);
        Assert.Equal(first.Sets, SportAppState.RemainingSets(state.ActiveWorkout!));
        Assert.True(await state.SkipOrReplaceExerciseAsync(first.Id));
        Assert.Equal(0, SportAppState.RemainingSets(state.ActiveWorkout!));
        await state.DiscardActiveWorkoutAsync();
        Assert.NotSame(draft, state.DraftFor(first));
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        File.Delete(_dbPath);
    }

    private sealed class InactivePlatform : IRestTimerService, IPlatformBridge
    {
        public bool IsRunning { get; private set; }
        public bool IsPaused => false;
        public int RemainingSeconds => 0;
        public string FormattedRemaining => "";
        public event Action? Changed { add { } remove { } }
        public event Action? Completed { add { } remove { } }
        public void Start(int seconds) => IsRunning = true;
        public void AddSeconds(int seconds) { }
        public void Pause() { }
        public void Resume() { }
        public void Skip() => IsRunning = false;
        public void Dispose() { }
        public Task ShareBytesAsync(string fileName, byte[] bytes, string title, string? message = null) => Task.CompletedTask;
        public Task CopyToClipboardAsync(string text) => Task.CompletedTask;
        public Task OpenUrlAsync(string url) => Task.CompletedTask;
        public Task<string?> PickTextFileAsync() => Task.FromResult<string?>(null);
        public string GetSystemTheme() => "light";
    }
}
