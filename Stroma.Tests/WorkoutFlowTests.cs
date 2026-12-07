using Microsoft.Data.Sqlite;
using Stroma.App.Services;
using Stroma.Core;

namespace Stroma.Tests;

public sealed class WorkoutFlowTests : IDisposable
{
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"stroma-workout-{Guid.NewGuid():N}.db");
    private readonly InactivePlatform _platform = new();

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TemplateAndFreeWorkoutUseTheSameConfirmedTarget(bool templateFirst)
    {
        SportAppState state = new(new SqliteSportRepository(_dbPath), _platform, _platform);
        await state.InitializeAsync();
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
        Assert.Equal("3", working.TargetRir);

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

        ExerciseProgress next = Assert.IsType<ExerciseProgress>(state.Recommend(completedWorking, workingPlan).Next);
        Assert.True(await state.ApplyRecommendationAsync(completedWorking.Id, workingPlan.Id, next));
        Assert.Equal(72.5m, state.Training.ProgressFor(press.Key).WorkingWeight);

        // Trigger early deload and start a deload workout
        Assert.True(await state.StartEarlyDeloadAsync());
        Assert.True(state.Training.Mesocycle!.IsDeloadWeek);

        Assert.Null(await state.StartWorkoutAsync("Разгрузка", [press.Key]));
        WorkoutDocument deload = Assert.IsType<WorkoutDocument>(state.ActiveWorkout);
        Assert.True(deload.IsDeload);
        Assert.Equal("4–5", deload.TargetRir);

        ExercisePlan deloadPlan = Assert.Single(deload.Plan.Exercises);
        Assert.Equal(2, deloadPlan.Sets);
        Assert.Equal(57.5m, deloadPlan.Weight);
        Assert.False(deloadPlan.IncreaseAllowed);
        await state.CompleteActiveWorkoutAsync();

        // Advance week out of deload -> Mesocycle 2, week 1; then disable
        Assert.True(await state.AdvanceMesocycleWeekAsync());
        Assert.Equal(2, state.Training.Mesocycle!.Number);
        Assert.Equal(1, state.Training.Mesocycle.CurrentWeek);
        Assert.False(state.Training.Mesocycle.IsDeloadWeek);

        Assert.True(await state.DisableMesocycleAsync());
        Assert.Null(state.Training.Mesocycle);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        File.Delete(_dbPath);
    }

    private sealed class InactivePlatform : IRestTimerService, IPlatformBridge
    {
        public bool IsRunning => false;
        public bool IsPaused => false;
        public int RemainingSeconds => 0;
        public string FormattedRemaining => "";
        public event Action? Changed { add { } remove { } }
        public event Action? Completed { add { } remove { } }
        public void Start(int seconds) { }
        public void AddSeconds(int seconds) { }
        public void Pause() { }
        public void Resume() { }
        public void Skip() { }
        public void Dispose() { }
        public Task ShareBytesAsync(string fileName, byte[] bytes, string title, string? message = null) => Task.CompletedTask;
        public Task CopyToClipboardAsync(string text) => Task.CompletedTask;
        public Task OpenUrlAsync(string url) => Task.CompletedTask;
        public Task<string?> PickTextFileAsync() => Task.FromResult<string?>(null);
        public string GetSystemTheme() => "light";
    }
}
