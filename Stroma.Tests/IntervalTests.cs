using Stroma.App.Components.Program;
using Stroma.App.Services;
using Stroma.Core;

namespace Stroma.Tests;

public sealed partial class WorkoutFlowTests
{
    private static readonly List<TimedInterval> Blocks =
        [new("Планка", 30, 5), new("Пауза", 10, Rest: true), new("Боковая", 60, 10)];

    [Fact]
    public void IntervalClockKeepsAbsoluteDeadlinesAndCountsOnlyWork()
    {
        DateTimeOffset start = DateTimeOffset.UnixEpoch;
        IntervalClock clock = new(Blocks, 5, start);
        Assert.Equal(-1, clock.Index);
        clock.Advance(start.AddSeconds(38));
        Assert.Equal(1, clock.Index);
        Assert.Equal(7, clock.Remaining(start.AddSeconds(38)));
        clock.Toggle(start.AddSeconds(39));
        clock = IntervalClock.Restore(Blocks, clock.Capture());
        clock.Advance(start.AddMinutes(2));
        Assert.Equal(6, clock.Remaining(start.AddMinutes(2)));
        clock.Toggle(start.AddMinutes(2));
        clock.Advance(start.AddSeconds(186));
        Assert.True(clock.Finished);
        Assert.Equal([30, 10, 60], clock.Actual);
        Assert.Equal(90, TimedInterval.Work(Blocks, clock.Actual));
    }

    [Fact]
    public void RestoreCatchesUpWithoutCountingRestAsWork()
    {
        DateTimeOffset now = DateTimeOffset.UnixEpoch;
        IntervalClock clock = new(Blocks, 0, now);
        IntervalClock restored = IntervalClock.Restore(Blocks, clock.Capture());
        restored.Advance(now.AddSeconds(44));
        Assert.Equal(2, restored.Index);
        Assert.Equal(56, restored.Remaining(now.AddSeconds(44)));
        Assert.Equal(30, TimedInterval.Work(Blocks, restored.Actual));
    }

    [Fact]
    public void SkippingAndStoppingPreserveOnlyElapsedTime()
    {
        DateTimeOffset start = DateTimeOffset.UnixEpoch;
        IntervalClock clock = new(Blocks, 5, start);
        clock.Skip(start);
        clock.Skip(start.AddSeconds(12));
        clock.Skip(start.AddSeconds(14));
        clock.Toggle(start.AddSeconds(39));
        clock.Skip(start.AddSeconds(100));
        Assert.Equal([12, 2, 25], clock.Actual);
        Assert.Equal(37, TimedInterval.Work(Blocks, clock.Actual));
    }

    [Fact]
    public void ImportDerivesTargetsAndPreservesSavedIntervals()
    {
        const string JSON = """
            {"exercises":[{"key":"timer","name":"Планка","mode":"duration","sets":1,"loadUnit":"time",
              "intervals":[{"name":"Планка","seconds":30,"step":5},{"name":"Отдых","seconds":10,"rest":true}]}]}
            """;
        TrainingLibrary library = TrainingImport.Parse(JSON, TrainingLibrary.Empty, true).Library!;
        PoolExercise exercise = Assert.Single(library.Exercises);
        Assert.Equal(30, exercise.DurationSeconds);
        Assert.Equal(5, exercise.DurationStep);
        ExerciseSetup setup = new(exercise, "kg");
        Assert.True(TrainingImport.SameSettings(exercise, setup.Build()));
        Assert.False(TimedInterval.Valid([new TimedInterval("Пауза", 10, Rest: true)]));
        Assert.False(TimedInterval.Valid([new TimedInterval("Работа", -1)]));
        Assert.False(TimedInterval.Valid([new TimedInterval("Работа", 30, -1)]));
    }

    [Fact]
    public void WizardAllowsFixedAndProgressiveIntervalsWithoutMixingRestIntoTargets()
    {
        ExerciseSetup form = new(null, "kg")
        {
            Name = "Планка", Mode = TrainingProgression.DURATION, UseIntervals = true
        };
        Assert.NotNull(form.LoadError());
        form.Intervals.AddRange(Blocks);
        Assert.Null(form.LoadError());
        Assert.Null(form.VolumeError());
        Assert.Equal(15, form.Build().DurationStep);
        form.ProgressTime = false;
        PoolExercise fixedPlan = form.Build();
        Assert.Equal(90, fixedPlan.DurationSeconds);
        Assert.Equal(0, fixedPlan.DurationStep);
        Assert.All(fixedPlan.Intervals!, b => Assert.Equal(0, b.Step));
        form.UseIntervals = false;
        Assert.Null(form.Build().Intervals);
        Assert.Equal(form.Seconds, form.Build().DurationSeconds);
    }

    [Theory]
    [InlineData(30, 60, 105)]
    [InlineData(40, 50, 90)]
    [InlineData(0, 60, 90)]
    public async Task IntervalProgressSurvivesReloadAsync(int first, int last, int target)
    {
        using SportAppState state = new(new SqliteSportRepository(_dbPath), _platform, _platform);
        await state.InitializeAsync();
        await state.SaveProfileAsync(state.Profile with { AutoApplyRecommendations = true });
        PoolExercise plank = new("timer", "Планка", 1, Mode: TrainingProgression.DURATION,
            DurationSeconds: 90, DurationStep: 15, Intervals: Blocks, LoadUnit: "time");
        Assert.True(await state.SaveTrainingAsync(state.Training with { Exercises = [plank] }));
        Assert.Null(await state.StartWorkoutAsync("Планка", [plank.Key]));
        ExercisePlan exercise = state.ActiveWorkout!.Plan.Exercises.Single();
        Assert.True(await state.SaveSetAsync(new SetInput(Guid.NewGuid(), exercise.Id, 0, 1, false, false, false,
            DurationSeconds: first + last, IntervalSeconds: [first, 10, last])));
        await state.CompleteActiveWorkoutAsync();
        await state.ReloadAllAsync();
        Assert.Equal([first, 10, last], state.History.First().Sets.Single().IntervalSeconds);
        ExercisePlan next = state.PreviewTarget(plank);
        Assert.Equal(target, next.TargetDurationSeconds);
        Assert.Equal(target == 105 ? 35 : 30, next.Intervals![0].Seconds);
        Assert.Equal(10, next.Intervals[1].Seconds);
        Assert.Equal(30, exercise.Intervals![0].Seconds);
    }
}
