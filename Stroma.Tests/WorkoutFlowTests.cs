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
