using Stroma.Core;

namespace Stroma.Tests;

public sealed class ProgressionTests
{
    private static readonly Guid EXERCISE_ID = Guid.Parse("e0403dae-6e39-44af-8f39-e225d2063b91");
    private static readonly ExercisePlan PLAN = new(EXERCISE_ID, "Приседания", 3, 8, 12, 30, 2.5m, 2, 120);
    private static SetInput Set(int repetitions = 12, int? rir = 2, decimal weight = 30, bool pain = false, bool warmup = false) => new(Guid.NewGuid(), EXERCISE_ID, weight, repetitions, rir, warmup, pain, false);
    [Fact] public void RaisesWeightOnlyWhenEverySetQualifies() { Recommendation result = Progression.Recommend(PLAN, new[] { Set(), Set(), Set() }); Assert.Equal(32.5m, result.Weight); }
    [Fact] public void KeepsWeightWithMissingRir() { Recommendation result = Progression.Recommend(PLAN, new[] { Set(), Set(rir: null), Set() }); Assert.Equal(30, result.Weight); }
    [Fact] public void KeepsWeightForIncompleteWorkout() { Recommendation result = Progression.Recommend(PLAN, new[] { Set(), Set() }); Assert.Equal(30, result.Weight); }
    [Fact] public void IgnoresWarmupSets() { Recommendation result = Progression.Recommend(PLAN, new[] { Set(), Set(), Set(warmup: true) }); Assert.Equal(30, result.Weight); }
    [Fact] public void MixedWeightsRequireReview() { Recommendation result = Progression.Recommend(PLAN, new[] { Set(), Set(weight: 32.5m), Set() }); Assert.True(result.RequiresReview); Assert.Equal(30, result.Weight); }
    [Fact] public void PainRequiresReview() { Recommendation result = Progression.Recommend(PLAN, new[] { Set(pain: true), Set(), Set() }); Assert.True(result.RequiresReview); }
    [Fact] public void AdaptationCanBlockIncrease() { Recommendation result = Progression.Recommend(PLAN with { IncreaseAllowed = false }, new[] { Set(), Set(), Set() }); Assert.Equal(30, result.Weight); }
    [Fact] public void TwoMissesSuggestOneStepReduction() { Recommendation result = Progression.Recommend(PLAN, new[] { Set(repetitions: 7), Set(), Set() }, new[] { Set(repetitions: 7), Set(), Set() }); Assert.Equal(27.5m, result.Weight); }
    [Fact] public void OneMissDoesNotReduceWeight() { Recommendation result = Progression.Recommend(PLAN, new[] { Set(repetitions: 7), Set(), Set() }, new[] { Set(), Set(), Set() }); Assert.Equal(30m, result.Weight); }
    [Fact] public void AdaptationLimitsVolumeAndPausesIncrease() { WorkoutPlan result = Adaptation.Apply(new(Guid.NewGuid(), "A", new() { PLAN }), 1); Assert.Equal(1, result.Exercises[0].Sets); Assert.Equal(4, result.Exercises[0].TargetRir); Assert.False(result.Exercises[0].IncreaseAllowed); }
    [Fact] public void FixedModeIncreasesAtLowerBound() { Recommendation result = Progression.Recommend(PLAN with { ProgressionMode = "fixed" }, new[] { Set(repetitions: 8), Set(repetitions: 8), Set(repetitions: 8) }); Assert.Equal(32.5m, result.Weight); }
    [Fact] public void PercentModeRoundsDownToEquipmentStep() { Recommendation result = Progression.Recommend(PLAN with { ProgressionMode = "percent", ProgressionPercent = 10 }, new[] { Set(), Set(), Set() }); Assert.Equal(32.5m, result.Weight); }
    [Fact] public void ManualModeDoesNotInventRir() { Recommendation result = Progression.Recommend(PLAN with { ProgressionMode = "manual" }, new[] { Set(rir: null) }); Assert.Equal(30, result.Weight); Assert.Contains("Ручной режим", result.Reason); }
    [Fact] public void RepetitionModeIncreasesTargetWithoutChangingWeight() { Recommendation result = Progression.Recommend(PLAN with { ProgressionMode = "reps" }, new[] { Set(repetitions: 8), Set(repetitions: 8), Set(repetitions: 8) }); Assert.Equal(9, result.Reps); Assert.Equal(30, result.Weight); }
    [Fact] public void SetModeHonorsConfiguredMaximum() { Recommendation result = Progression.Recommend(PLAN with { ProgressionMode = "sets", MaxSets = 3 }, new[] { Set(), Set(), Set() }); Assert.Null(result.Sets); }
    [Fact] public void DurationModeRequiresActualDuration() { ExercisePlan plan = PLAN with { ProgressionMode = "duration", TargetDurationSeconds = 30, DurationStep = 5 }; Recommendation result = Progression.Recommend(plan, new[] { Set(), Set(), Set() }); Assert.Null(result.DurationSeconds); }
    [Fact] public void DurationModeIncreasesOnlyWithRecordedResults() { ExercisePlan plan = PLAN with { ProgressionMode = "duration", TargetDurationSeconds = 30, DurationStep = 5 }; Recommendation result = Progression.Recommend(plan, new[] { Set() with { DurationSeconds = 30 }, Set() with { DurationSeconds = 30 }, Set() with { DurationSeconds = 30 } }); Assert.Equal(35, result.DurationSeconds); }
    [Fact] public void DistanceModeRequiresRecordedDistances() { ExercisePlan plan = PLAN with { ProgressionMode = "distance", TargetDistance = 100, DistanceStep = 25 }; Recommendation result = Progression.Recommend(plan, new[] { Set() with { Distance = 100 }, Set() with { Distance = 100 }, Set() with { Distance = 100 } }); Assert.Equal(125m, result.Distance); }
    [Fact] public void WaveUsesExplicitBaseAndNextPhaseWithoutCompounding() { ExercisePlan plan = PLAN with { ProgressionMode = "wave", WaveBaseWeight = 40, WavePercentages = new() { 75, 85, 65 }, WaveIndex = 0 }; Recommendation result = Progression.Recommend(plan, new[] { Set(), Set(), Set() }); Assert.Equal(32.5m, result.Weight); Assert.Equal(1, result.WaveIndex); }
    [Fact] public void StartingWeightRoundsDownToEquipmentStep() { Assert.Equal(40m, Progression.StartingWeight(70m, 0.6m, 2.5m)); }
    [Fact] public void AdaptationRequiresTimeSessionsAndConfirmedRecovery() { DateTimeOffset start = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero); Assert.False(Adaptation.CanAdvance(1, start, start.AddDays(7), 2, false)); Assert.False(Adaptation.CanAdvance(1, start, start.AddDays(6), 2, true)); Assert.False(Adaptation.CanAdvance(2, start, start.AddDays(7), 2, true)); Assert.True(Adaptation.CanAdvance(1, start, start.AddDays(7), 2, true)); }
    [Fact] public void AdaptationDoesNotAdvanceLegacyWeekWithoutStart() { Assert.False(Adaptation.CanAdvance(1, null, DateTimeOffset.UtcNow, 2, true)); }
}
