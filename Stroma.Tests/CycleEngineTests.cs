using Stroma.Core;
using Stroma.Core.Legacy;

namespace Stroma.Tests;

public sealed class CycleEngineTests
{
    [Fact]
    public void SharedWeightUpdatesAcrossAllMatchingDaysInCycle()
    {
        ProgramDocument starter = StarterProgram.Create();
        ExercisePlan benchDayA = starter.Workouts[0].Exercises.First(e => e.Name == "Жим лёжа");
        Recommendation rec = new(42.5m, "Готово к повышению");

        ProgramDocument updated = CycleEngine.ApplyRecommendationAcrossCycle(starter, benchDayA.Id, rec);

        ExercisePlan updatedDayA = updated.Workouts[0].Exercises.First(e => e.Name == "Жим лёжа");
        ExercisePlan updatedDayC = updated.Workouts[2].Exercises.First(e => e.Name == "Жим лёжа");
        Assert.Equal(42.5m, updatedDayA.Weight);
        Assert.Equal(42.5m, updatedDayC.Weight);
        Assert.Equal(starter.Version + 1, updated.Version);
    }

    [Fact]
    public void IndependentSlotWeightDoesNotOverwriteOtherDays()
    {
        ExercisePlan benchA = new(Guid.NewGuid(), "Жим лёжа", 3, 8, 12, 60m, 2.5m, 120, CanonicalKey: "bench", UseSharedWeight: false);
        ExercisePlan benchC = new(Guid.NewGuid(), "Жим лёжа", 3, 12, 15, 45m, 2.5m, 90, CanonicalKey: "bench", UseSharedWeight: true);
        ProgramDocument prog = new(Guid.NewGuid(), "Test", 1, new()
        {
            new(Guid.NewGuid(), "A", new() { benchA }),
            new(Guid.NewGuid(), "C", new() { benchC })
        });

        ProgramDocument updated = CycleEngine.ApplyRecommendationAcrossCycle(prog, benchA.Id, new(62.5m, "OK"));

        Assert.Equal(62.5m, updated.Workouts[0].Exercises[0].Weight);
        Assert.Equal(45m, updated.Workouts[1].Exercises[0].Weight);
    }

    [Fact]
    public void AlternateExerciseSwitchesOnEvenCycles()
    {
        ProgramDocument starter = StarterProgram.Create();
        WorkoutPlan dayC = starter.Workouts[2];

        WorkoutPlan cycle1 = CycleEngine.ResolveForCycle(dayC, 1);
        WorkoutPlan cycle2 = CycleEngine.ResolveForCycle(dayC, 2);

        Assert.Contains(cycle1.Exercises, e => e.Name == "Подъём на бицепс");
        Assert.Contains(cycle2.Exercises, e => e.Name == "Разгибания на трицепс");
    }

    [Fact]
    public void AdvanceDayAndCycleIncrementsCycleWhenWrapping()
    {
        (int d1, int c1) = CycleEngine.AdvanceDayAndCycle(0, 3, 5, 1, true);
        (int d2, int c2) = CycleEngine.AdvanceDayAndCycle(2, 3, 5, 1, true);
        (int dHome, int cHome) = CycleEngine.AdvanceDayAndCycle(4, 3, 5, 2, false);

        Assert.Equal((1, 1), (d1, c1));
        Assert.Equal((0, 2), (d2, c2));
        Assert.Equal((4, 2), (dHome, cHome));
    }
}
