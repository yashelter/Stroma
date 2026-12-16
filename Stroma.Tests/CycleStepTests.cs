using Stroma.App.Services;
using Stroma.Core;

namespace Stroma.Tests;

public sealed partial class WorkoutFlowTests
{
    [Theory]
    [InlineData(true, CycleStepScope.Once, 66.25, 62.5)]
    [InlineData(false, CycleStepScope.UntilEnd, 65, 62.5)]
    [InlineData(true, CycleStepScope.Always, 65, 61.25)]
    public async Task EditCycleAfterCompletionAsync(bool automatic, CycleStepScope scope, decimal peak, decimal start)
    {
        using SportAppState state = new(new SqliteSportRepository(_dbPath), _platform, _platform);
        await state.InitializeAsync();
        await state.SaveProfileAsync(state.Profile with { AutoApplyRecommendations = automatic });
        PoolExercise press = new("press", "Жим", 1, 60m, 2.5m, [12, 10, 8, 6]);
        TrainingLibrary pool = Assert.IsType<TrainingLibrary>(TrainingImport.MergeExercises([press], state.Training).Library);
        pool.Progress[press.Key] = new ExerciseProgress(Stage: 1);
        Assert.True(await state.SaveTrainingAsync(pool));
        Assert.Null(await state.StartWorkoutAsync("Жим", [press.Key]));
        ExercisePlan plan = Assert.Single(state.ActiveWorkout!.Plan.Exercises);
        Assert.True(await state.SaveSetAsync(new SetInput(Guid.NewGuid(), plan.Id, 62.5m, 10, false, false, false)));
        await state.CompleteActiveWorkoutAsync();
        WorkoutDocument workout = state.LastCompleted!;
        ExerciseProgress next = Assert.IsType<ExerciseProgress>(state.CycleTarget(workout, plan));
        Assert.True(await state.ChangeCycleStepAsync(workout.Id, plan.Id, next, 1.25m, scope));
        Assert.False(await state.ChangeCycleStepAsync(workout.Id, plan.Id, next, 5m, scope));
        await state.ReloadAllAsync();
        WorkoutDocument saved = Assert.Single(state.History);
        Assert.Equal(62.5m, Assert.Single(saved.Plan.Exercises).Weight);
        Assert.Equal(63.75m, saved.AcceptedRecommendations![plan.Id].Weight);
        Assert.Single(saved.AcceptedExerciseIds!);
        PoolExercise updated = Assert.Single(state.Training.Exercises);
        ExerciseProgress progress = Assert.IsType<ExerciseProgress>(state.CycleTarget(saved, plan));
        Assert.Equal(new decimal[] { 60m, 62.5m, 63.75m, peak }, progress.CycleWeights);
        Assert.Equal(start, TrainingProgression.NextCycleTarget(updated, progress with { Stage = 3 }).Weight);
        Assert.Null(await state.StartWorkoutAsync("Жим", [press.Key]));
        ExercisePlan current = Assert.Single(state.ActiveWorkout!.Plan.Exercises);
        Assert.Equal(63.75m, current.Weight);
        Assert.True(await state.SaveSetAsync(new SetInput(Guid.NewGuid(), current.Id, current.Weight, 8, false, false, false)));
        await state.CompleteActiveWorkoutAsync();
        if (!automatic)
        {
            ExerciseProgress pending = state.Recommend(state.LastCompleted!, current).Next!;
            Assert.True(await state.ApplyRecommendationAsync(state.LastCompleted!.Id, current.Id, pending));
        }
        Assert.Null(state.CycleTarget(saved, plan));
        Assert.Equal(peak, TrainingProgression.Resolve(updated, state.Training.ProgressFor(press.Key)).Weight);
    }

    [Fact]
    public void ReplacingPermanentStepAtRolloverRestoresBaseStep()
    {
        PoolExercise press = new("press", "Жим", 1, 60m, 2.5m, [12, 10]);
        ExerciseProgress next = new(Cycle: 2, CycleStart: 62.5m);
        (PoolExercise item, ExerciseProgress progress, CycleStepEdit edit) =
            CycleStepEdit.Preview(press, next, 5m, CycleStepScope.Always);
        Assert.Equal(65m, progress.CycleStart);
        (PoolExercise reverted, ExerciseProgress target, _) =
            CycleStepEdit.Preview(item, progress, 0m, CycleStepScope.Once, edit);
        Assert.Equal(60m, target.CycleStart);
        Assert.Equal(2.5m, reverted.Step);
        Assert.False(CycleStepEdit.IsValid(0m, CycleStepScope.Always, 1));
        Assert.False(CycleStepEdit.IsValid(1m, CycleStepScope.UntilEnd, 0));
    }
}
