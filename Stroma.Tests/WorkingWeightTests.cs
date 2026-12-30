using Stroma.App.Services;
using Stroma.Core;
using static Stroma.Core.TrainingProgression;

namespace Stroma.Tests;

public sealed partial class WorkoutFlowTests
{
    [Fact]
    public async Task WorkingWeightSurvivesReloadWithoutRestartingCycleAsync()
    {
        using SportAppState state = new(new SqliteSportRepository(_dbPath), _platform, _platform);
        await state.InitializeAsync();
        PoolExercise press = new("press", "Жим", 3, 60m, 2.5m, [12, 10, 8, 6]);
        ExerciseProgress before = new(7, 3, 1, 65m, CycleWeights: [65m, 67.5m, 67.5m, 68.75m]);
        Assert.True(await state.SaveTrainingAsync(state.Training with
        {
            Exercises = [press], Progress = new() { [press.Key] = before }
        }));
        TrainingLibrary original = state.Training;
        ExerciseProgress changed = ChangeWorkingWeight(press, before, 62m);
        Assert.True(await state.SaveTrainingAsync(original with { Progress = new() { [press.Key] = changed } }));
        Assert.False(await state.SaveTrainingAsync(original));
        ExerciseProgress saved = state.Training.ProgressFor(press.Key);
        Assert.Equal(8, saved.Revision);
        Assert.Equal(3, saved.Cycle);
        Assert.Equal(1, saved.Stage);
        Assert.Equal(65m, saved.CycleStart);
        Assert.Equal([65m, 62m, 62m, 63.25m], saved.CycleWeights);
        Assert.Equal(67.5m, Resolve(press, before).Weight);
        Assert.Equal(62m, state.PreviewTarget(press).Weight);
        Assert.Equal(10, Resolve(press, saved).MinReps);
        Assert.Equal(62m, NextCycleTarget(press, saved).Weight);
        Assert.Equal(67.5m, NextCycleTarget(press, saved with { Stage = 3 }).Weight);
        Assert.Equal(60m, state.Training.Exercises.Single(e => e.Key == press.Key).StartWeight);
    }

    [Theory]
    [InlineData(DOUBLE)]
    [InlineData(MANUAL)]
    public void WorkingWeightChangesOnlyTheCurrentTarget(string mode)
    {
        PoolExercise press = new("press", "Жим", 3, 60m, Mode: mode, RepsByStage: [10]);
        ExerciseProgress before = new(Revision: 5, WorkingWeight: 70m);
        Assert.Same(before, ChangeWorkingWeight(press, before, 70m));
        ExerciseProgress changed = ChangeWorkingWeight(press, before, 64m);
        Assert.Equal(6, changed.Revision);
        Assert.Equal(64m, Resolve(press, changed).Weight);
        Assert.Equal(60m, Resolve(press, new()).Weight);
        Assert.Throws<ArgumentOutOfRangeException>(() => ChangeWorkingWeight(press, before, -1m));
    }

    [Fact]
    public void BodyweightCanReturnToZeroAddedLoad()
    {
        PoolExercise pull = new("pull", "Подтягивания", 3, RepsByStage: [10, 8, 6], LoadUnit: "bodyweight");
        ExerciseProgress changed = ChangeWorkingWeight(pull, new(Stage: 1), 0);
        Assert.Equal([0m, 0m, 2.5m], changed.CycleWeights);
        Assert.Throws<ArgumentOutOfRangeException>(() => ChangeWorkingWeight(pull with { LoadUnit = "kg" }, new(), 0));
    }
}
