using Stroma.Core;

namespace Stroma.Tests;

public sealed class MesocycleEngineTests
{
    [Fact]
    public void DeloadReducesSetsWithCeilingMinOneRoundsWeightToStepAndDisablesIncrease()
    {
        MesocycleState deload = new(Number: 1, WorkingWeeks: 5, CurrentWeek: 5, IsDeloadWeek: true,
            DeloadWeightFactor: 0.82m, DeloadSetFactor: 0.5m);

        ExercisePlan strengthThreeSets = new(Guid.NewGuid(), "Жим", 3, 8, 12, 60m, 2.5m, 120);
        ExercisePlan singleSet = new(Guid.NewGuid(), "Становая", 1, 5, 5, 100m, 2.5m, 180);
        ExercisePlan timed = new(Guid.NewGuid(), "Планка", 3, 1, 1, 0m, 1m, 60,
            ProgressionMode: TrainingProgression.DURATION, LoadUnit: "time", TargetDurationSeconds: 45);

        WorkoutPlan applied = MesocycleEngine.Apply(
            new WorkoutPlan(Guid.NewGuid(), "День А", [strengthThreeSets, singleSet, timed]), deload);

        // 3 * 0.5 = 1.5 -> Ceiling = 2; 60 * 0.82 = 49.2 -> Floor(49.2 / 2.5) * 2.5 = 47.5
        Assert.Equal(2, applied.Exercises[0].Sets);
        Assert.Equal(47.5m, applied.Exercises[0].Weight);
        Assert.False(applied.Exercises[0].IncreaseAllowed);

        // 1 * 0.5 = 0.5 -> Ceiling = 1; 100 * 0.82 = 82 -> Floor(82 / 2.5) * 2.5 = 80
        Assert.Equal(1, applied.Exercises[1].Sets);
        Assert.Equal(80m, applied.Exercises[1].Weight);
        Assert.False(applied.Exercises[1].IncreaseAllowed);

        // Time-based exercise reduces sets and disables increase, keeps weight 0
        Assert.Equal(2, applied.Exercises[2].Sets);
        Assert.Equal(0m, applied.Exercises[2].Weight);
        Assert.False(applied.Exercises[2].IncreaseAllowed);
    }

    [Fact]
    public void NonDeloadApplyLeavesPlanUntouched()
    {
        MesocycleState working = new(Number: 1, WorkingWeeks: 5, CurrentWeek: 3, IsDeloadWeek: false);
        ExercisePlan exercise = new(Guid.NewGuid(), "Жим", 3, 8, 12, 60m, 2.5m, 120);
        WorkoutPlan plan = new(Guid.NewGuid(), "А", [exercise]);

        Assert.Same(plan, MesocycleEngine.Apply(plan, working));
        Assert.Same(plan, MesocycleEngine.Apply(plan, null));
        Assert.Equal("2", MesocycleEngine.TargetRir(working));
    }

    [Fact]
    public void AdvanceWeekAndStartEarlyDeloadTransitionCorrectly()
    {
        DateTimeOffset t0 = new(2026, 5, 1, 10, 0, 0, TimeSpan.Zero);
        MesocycleState state = new(Number: 1, WorkingWeeks: 3, CurrentWeek: 1, IsDeloadWeek: false, WeekStartedAt: t0);
        Assert.Equal("3", MesocycleEngine.TargetRir(state));

        state = MesocycleEngine.AdvanceWeek(state, t0.AddDays(7));
        Assert.Equal(2, state.CurrentWeek);
        Assert.False(state.IsDeloadWeek);
        Assert.Equal("2", MesocycleEngine.TargetRir(state));

        state = MesocycleEngine.AdvanceWeek(state, t0.AddDays(14));
        Assert.Equal(3, state.CurrentWeek);
        Assert.False(state.IsDeloadWeek);

        state = MesocycleEngine.AdvanceWeek(state, t0.AddDays(21));
        Assert.True(state.IsDeloadWeek);
        Assert.Equal("4–5", MesocycleEngine.TargetRir(state));

        state = MesocycleEngine.AdvanceWeek(state, t0.AddDays(28));
        Assert.Equal(2, state.Number);
        Assert.Equal(1, state.CurrentWeek);
        Assert.False(state.IsDeloadWeek);
        Assert.Equal(t0.AddDays(28), state.WeekStartedAt);

        MesocycleState early = MesocycleEngine.StartEarlyDeload(state, t0.AddDays(30));
        Assert.Equal(2, early.Number);
        Assert.True(early.IsDeloadWeek);
        Assert.Equal(t0.AddDays(30), early.WeekStartedAt);
    }

    [Fact]
    public void AiPromptIncludesMesocycleOnlyWhenAdaptationIsInactive()
    {
        MesocycleState meso = new(Number: 1, WorkingWeeks: 5, CurrentWeek: 2);
        ProfileInput normal = new("Alex", 30, 180m, 80m, "Гипертрофия", "UTC");
        ProfileInput adapting = normal with { AdaptationWeek = 2 };

        string withMeso = AiPromptBuilder.BuildPrompt(AnalysisKind.TrainingWeek, normal, mesocycle: meso);
        string withAdaptation = AiPromptBuilder.BuildPrompt(AnalysisKind.TrainingWeek, adapting, mesocycle: meso);

        Assert.Contains("Мезоцикл: #1", withMeso);
        Assert.DoesNotContain("Мезоцикл:", withAdaptation);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2.5)]
    [InlineData(5)]
    public void DeloadKeepsSmallWeightsPositive(decimal weight)
    {
        ExercisePlan plan = new(Guid.NewGuid(), "Жим", 3, 8, 12, weight, 2.5m, 120);
        ExercisePlan deload = MesocycleEngine.Apply(plan, new MesocycleState(IsDeloadWeek: true));
        Assert.InRange(deload.Weight, Math.Min(weight, plan.Step), weight);
    }
}
