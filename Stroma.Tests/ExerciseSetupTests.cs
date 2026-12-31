using Stroma.App.Components.Program;
using Stroma.Core;

namespace Stroma.Tests;

public sealed class ExerciseSetupTests
{
    [Fact]
    public void VolumeStepChecksAndSavesVisibleSetCounts()
    {
        PoolExercise saved = new("leg-press", "Жим ногами", 2, 60, RepsByStage: [15, 13, 11, 10]);
        ExerciseSetup form = new(saved, "kg") { Sets = 0 };
        Assert.NotNull(form.VolumeError());
        form.Sets = 4;
        Assert.Null(form.VolumeError());
        Assert.Equal(4, form.Build().Sets);
        Assert.Null(form.Build().SetsByStage);

        form.SelectSets(true);
        form.Stages[2].Sets = 0;
        Assert.NotNull(form.VolumeError());
        form.Stages[2].Sets = 3;
        Assert.Null(form.VolumeError());
        Assert.Equal([4, 4, 3, 5], form.Build().SetsByStage);
        Assert.Equal(2, saved.Sets);
    }

    [Fact]
    public void WizardPreviewMatchesTargetsAcrossStagesAndNextCycle()
    {
        ExerciseSetup form = new(null, "kg") { Name = "Жим", StartWeight = 60 };
        Assert.Null(form.LoadError());
        Assert.Null(form.Build().SetsByStage);
        form.SelectSets(true);
        PoolExercise exercise = form.Build();
        Assert.Equal([3, 3, 4, 4], exercise.SetsByStage);
        Assert.Equal([12, 10, 8, 6], exercise.RepsByStage);
        Assert.Null(form.StagesError());
        for (int i = 0; i < form.Stages.Count; i++)
        {
            ExercisePlan target = TrainingProgression.Resolve(exercise, new ExerciseProgress(Stage: i));
            Assert.Equal(form.StageWeight(i), target.Weight);
            Assert.Equal(form.Stages[i].Sets, target.Sets);
            Assert.Equal(form.Stages[i].Reps, target.MinReps);
        }
        ExercisePlan next = TrainingProgression.NextCycleTarget(exercise, new ExerciseProgress(Stage: 3));
        Assert.Equal(62.5m, next.Weight);
        Assert.Equal(3, next.Sets);
        Assert.Equal(12, next.MinReps);
    }

    [Fact]
    public void EditingDoesNotMutateTheOriginalStagesOrResetProgressOnRename()
    {
        PoolExercise saved = new("bench", "Жим", 3, 60, 2.5m, [12, 10], SetsByStage: [3, 4]);
        ExerciseSetup form = new(saved, "lb") { Name = "Жим лёжа" };
        Assert.True(TrainingImport.SameSettings(saved, form.Build()));
        Assert.Equal(saved.Key, form.ExerciseKey);
        form.Stages[0].Reps = 8;
        Assert.NotNull(form.StagesError());
        Assert.Equal(12, saved.RepsByStage![0]);
        form.Stages.RemoveAt(1);
        form.AddStage();
        Assert.Equal(6, form.Stages[1].Reps);
        Assert.Null(form.StagesError());
        form.SelectSets(false);
        Assert.Null(form.Build().SetsByStage);
    }

    [Theory]
    [InlineData("Жим лёжа", TrainingProgression.CYCLE, "kg")]
    [InlineData("Жим гантелей сидя", TrainingProgression.DOUBLE, "kg")]
    [InlineData("Подтягивания", TrainingProgression.DOUBLE, "bodyweight")]
    [InlineData("Планка", TrainingProgression.DURATION, "time")]
    public void SuggestedDefaultsMatchTheSelectedExercise(string name, string mode, string unit)
    {
        ExerciseSetup form = new(null, "kg") { Name = name };
        form.UseCatalogDefaults(ExerciseCatalog.Find(name));
        Assert.Equal(mode, form.Mode);
        Assert.Equal(unit, form.Build().LoadUnit);
        Assert.Equal(unit == "kg", form.LoadError() != null);
    }

    [Fact]
    public void ModeSwitchClearsCycleFieldsAndValidatesOnlyVisibleInputs()
    {
        ExerciseSetup form = new(null, "kg") { Name = "Тест", StartWeight = 50 };
        form.SelectSets(true);
        form.Stages[0].Sets = 0;
        Assert.NotNull(form.StagesError());
        form.Mode = TrainingProgression.DURATION;
        form.Seconds = 0;
        Assert.NotNull(form.LoadError());
        form.Seconds = 30;
        Assert.Null(form.LoadError());
        PoolExercise result = form.Build();
        Assert.Null(result.RepsByStage);
        Assert.Null(result.SetsByStage);
        Assert.Equal(0m, result.StartWeight);
        Assert.Equal(30, result.DurationSeconds);
    }
}
