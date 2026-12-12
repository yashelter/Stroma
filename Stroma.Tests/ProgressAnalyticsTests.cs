using Stroma.Core;

namespace Stroma.Tests;

public sealed class ProgressAnalyticsTests
{
    [Fact]
    public void MeasurementsExcludeMissingValuesAndRespectInclusiveDates()
    {
        DateTimeOffset first = new(2026, 5, 1, 12, 0, 0, TimeSpan.Zero);
        MeasurementInput[] entries = [new(Guid.NewGuid(), first, 80, null), new(Guid.NewGuid(), first.AddDays(1), null, 90), new(Guid.NewGuid(), first.AddDays(2), 79, 89), new(Guid.NewGuid(), first.AddDays(3), 78, 88)];
        IReadOnlyList<ChartPoint> values = ProgressAnalytics.Measurements(entries, true, first.Date, first.AddDays(2).Date);
        Assert.Equal(2, values.Count);
        Assert.Equal(80, values[0].Value);
        Assert.Equal(79, values[1].Value);
    }
    [Fact]
    public void RollingWeightUsesCalendarDaysAndDoesNotInventMissingDays()
    {
        DateTime localDay = new(2026, 5, 4, 12, 0, 0, DateTimeKind.Local); DateTimeOffset start = new(localDay);
        MeasurementInput[] entries = [new(Guid.NewGuid(), start, 80, null), new(Guid.NewGuid(), start.AddHours(1), 82, null), new(Guid.NewGuid(), start.AddDays(6), 79, null), new(Guid.NewGuid(), start.AddDays(7), 78, null), new(Guid.NewGuid(), start.AddDays(8), null, 90)];
        IReadOnlyList<ChartPoint> points = ProgressAnalytics.RollingWeight(entries, localDay.Date, localDay.Date.AddDays(8));
        Assert.Equal(3, points.Count); Assert.Equal(81m, points[0].Value); Assert.Equal(80m, points[1].Value); Assert.Equal(78.5m, points[2].Value);
    }

    [Fact]
    public void WeeklyVolumeUsesCompletedWorkingSetsOnlyAndOmitsEmptyWeeks()
    {
        DateTime localDay = new(2026, 5, 4, 12, 0, 0, DateTimeKind.Local); DateTimeOffset start = new(localDay); Guid exerciseId = Guid.NewGuid();
        WorkoutPlan plan = new(Guid.NewGuid(), "A", new());
        WorkoutDocument done = new(Guid.NewGuid(), Guid.NewGuid(), 1, plan, start, start.AddHours(1), new() { new(Guid.NewGuid(), exerciseId, 20, 10, false, false, false), new(Guid.NewGuid(), exerciseId, 10, 10, true, false, false) }, 1);
        WorkoutDocument incomplete = done with { Id = Guid.NewGuid(), StartedAt = start.AddDays(7), CompletedAt = null };
        WorkoutDocument warmupOnly = done with { Id = Guid.NewGuid(), StartedAt = start.AddDays(14), Sets = new() { new(Guid.NewGuid(), exerciseId, 10, 10, true, false, false) } };
        IReadOnlyList<ChartPoint> points = ProgressAnalytics.WeeklyWorkingVolume(new[] { done, incomplete, warmupOnly }, localDay.Date, localDay.Date.AddDays(20));
        Assert.Single(points); Assert.Equal(200m, points[0].Value); Assert.Equal(localDay.Date, points[0].At.LocalDateTime.Date);
    }
    [Fact]
    public void WeeklyVolumeIncludesWholeWeeksIntersectingPeriod()
    {
        DateTime localDay = new(2026, 5, 4, 12, 0, 0, DateTimeKind.Local); DateTimeOffset start = new(localDay); Guid exerciseId = Guid.NewGuid();
        WorkoutDocument workout = new(Guid.NewGuid(), Guid.NewGuid(), 1, new(Guid.NewGuid(), "A", new()), start, start.AddHours(1), new() { new(Guid.NewGuid(), exerciseId, 20, 10, false, false, false) }, 1);
        IReadOnlyList<ChartPoint> points = ProgressAnalytics.WeeklyWorkingVolume(new[] { workout }, localDay.Date.AddDays(2), localDay.Date.AddDays(3));
        Assert.Single(points); Assert.Equal(200m, points[0].Value);
    }
    [Fact]
    public void EstimatedMaximumUsesOnlyRecordedWorkingSets()
    {
        DateTime localDay = new(2026, 5, 4, 12, 0, 0, DateTimeKind.Local); DateTimeOffset start = new(localDay); Guid exerciseId = Guid.NewGuid();
        ExercisePlan exercise = new(exerciseId, "Жим", 1, 8, 12, 30, 2.5m, 120);
        WorkoutDocument workout = new(Guid.NewGuid(), Guid.NewGuid(), 1, new(Guid.NewGuid(), "A", new() { exercise }), start, start.AddHours(1), new() { new(Guid.NewGuid(), exerciseId, 30, 10, false, false, false), new(Guid.NewGuid(), exerciseId, 100, 1, true, false, false) }, 1);
        IReadOnlyList<ChartPoint> points = ProgressAnalytics.EstimatedOneRepMax(new[] { workout }, "Жим", localDay.Date, localDay.Date);
        Assert.Single(points); Assert.Equal(40m, points[0].Value);
    }
    [Fact]
    public void OneRepetitionUsesRecordedWeightAsMaximum()
    {
        DateTime localDay = new(2026, 5, 4, 12, 0, 0, DateTimeKind.Local); DateTimeOffset start = new(localDay); Guid exerciseId = Guid.NewGuid();
        ExercisePlan exercise = new(exerciseId, "Жим", 1, 1, 1, 100, 2.5m, 120);
        WorkoutDocument workout = new(Guid.NewGuid(), Guid.NewGuid(), 1, new(Guid.NewGuid(), "A", new() { exercise }), start, start.AddHours(1), new() { new(Guid.NewGuid(), exerciseId, 100, 1, false, false, false) }, 1);
        IReadOnlyList<ChartPoint> points = ProgressAnalytics.EstimatedOneRepMax(new[] { workout }, "Жим", localDay.Date, localDay.Date);
        Assert.Single(points); Assert.Equal(100m, points[0].Value);
    }

    [Fact]
    public void MuscleDistributionSplitsByConjunctionWithoutBreakingWordsContainingLetterI()
    {
        DateTime localDay = new(2026, 5, 6, 12, 0, 0, DateTimeKind.Local); // Wednesday
        DateTimeOffset start = new(localDay);
        Guid benchId = Guid.NewGuid();
        ExercisePlan bench = new(benchId, "Жим лёжа", 3, 8, 12, 60m, 2.5m, 120);
        WorkoutDocument workout = new(
            Guid.NewGuid(), Guid.Empty, 0, new WorkoutPlan(Guid.NewGuid(), "А", [bench]),
            start, start.AddHours(1),
            [
                new SetInput(Guid.NewGuid(), benchId, 40m, 8, true, false, false),
                new SetInput(Guid.NewGuid(), benchId, 60m, 10, false, false, false),
                new SetInput(Guid.NewGuid(), benchId, 60m, 10, false, false, false),
                new SetInput(Guid.NewGuid(), benchId, 60m, 10, false, false, false)
            ], 1);

        IReadOnlyList<MuscleVolumeStat> stats = ProgressAnalytics.MuscleDistribution([workout], localDay.Date, localDay.Date);
        Assert.Contains(stats, s => s.MuscleGroup == "Грудь" && s.DirectSets == 3 && s.IndirectSets == 0);
        Assert.Contains(stats, s => s.MuscleGroup == "Трицепс" && s.DirectSets == 3 && s.IndirectSets == 0);
        Assert.Contains(stats, s => s.MuscleGroup == "Плечи" && s.DirectSets == 0 && s.IndirectSets == 3);
        Assert.DoesNotContain(stats, s => s.MuscleGroup.Contains("Тр") && s.MuscleGroup != "Трицепс");

        // CurrentWeekMuscleDistribution includes workouts from the same Mon-Sun week and excludes prior weeks
        WorkoutDocument priorWeek = workout with
        {
            Id = Guid.NewGuid(),
            StartedAt = start.AddDays(-7),
            CompletedAt = start.AddDays(-7).AddHours(1)
        };
        IReadOnlyList<MuscleVolumeStat> weekStats = ProgressAnalytics.CurrentWeekMuscleDistribution([workout, priorWeek], localDay);
        Assert.Equal(3, weekStats.Single(s => s.MuscleGroup == "Грудь").DirectSets);

        // WeeklyAverageMuscleDistribution: <=7 days returns actual sets; >7 days returns weekly average
        IReadOnlyList<WeeklyMuscleVolumeStat> sevenDay = ProgressAnalytics.WeeklyAverageMuscleDistribution(
            [workout, priorWeek], localDay.Date.AddDays(-6), localDay.Date);
        WeeklyMuscleVolumeStat chest7 = sevenDay.Single(s => s.MuscleGroup == "Грудь");
        Assert.Equal(3, chest7.TotalDirectSets);
        Assert.Equal(3m, chest7.DirectSetsPerWeek);

        WorkoutDocument twoWeeksAgo = workout with
        {
            Id = Guid.NewGuid(),
            StartedAt = start.AddDays(-13),
            CompletedAt = start.AddDays(-13).AddHours(1)
        };
        IReadOnlyList<WeeklyMuscleVolumeStat> fourteenDay = ProgressAnalytics.WeeklyAverageMuscleDistribution(
            [workout, twoWeeksAgo], localDay.Date.AddDays(-13), localDay.Date);
        WeeklyMuscleVolumeStat chest14 = fourteenDay.Single(s => s.MuscleGroup == "Грудь");
        Assert.Equal(6, chest14.TotalDirectSets);
        Assert.Equal(3m, chest14.DirectSetsPerWeek);

        // For a new user with a 30-day filter whose first workout was 2 days ago, empty earlier weeks do not dilute the weekly average
        IReadOnlyList<WeeklyMuscleVolumeStat> monthForNewUser = ProgressAnalytics.WeeklyAverageMuscleDistribution(
            [workout], localDay.Date.AddDays(-29), localDay.Date);
        WeeklyMuscleVolumeStat chestNewUser = monthForNewUser.Single(s => s.MuscleGroup == "Грудь");
        Assert.Equal(3, chestNewUser.TotalDirectSets);
        Assert.Equal(3m, chestNewUser.DirectSetsPerWeek);
    }

    [Theory]
    [InlineData("Гипертрофия", 0, 2150)]
    [InlineData("Набор массы", 2, 1900)]
    [InlineData("Набор массы", 1, 2000)]
    [InlineData("Снижение веса", 0, 1850)]
    [InlineData("Сушка", -1, 2000)]
    [InlineData("Поддержание формы", 0, 2000)]
    [InlineData("Поддержание формы", 1, 1900)]
    [InlineData("Поддержание формы", -1, 2100)]
    public void CalorieTargetsFollowRecentTrendAndGoal(string goal, int delta, int expected)
    {
        DateTimeOffset start = new(2026, 5, 1, 12, 0, 0, TimeSpan.Zero);
        ProfileInput profile = new("Анна", null, null, null, goal, "UTC", Units: "lb");
        List<MeasurementInput> weights = [new(Guid.NewGuid(), start.AddYears(-1), 35, null)];
        weights.AddRange(Enumerable.Range(0, 4).Select(i => new MeasurementInput(Guid.NewGuid(), start.AddDays(i * 5), 80 + delta * i / 3m, null)));
        List<NutritionInput> food = Enumerable.Range(0, 10)
            .Select(i => new NutritionInput(Guid.NewGuid(), start.AddDays(i), 2000, null, null, null, null, null, null)).ToList();
        CalorieRecommendation result = ProgressAnalytics.RecommendCalories(profile, weights, food);
        Assert.Equal(expected, result.SuggestedCalories);
        Assert.Contains("фунт.", result.Reason);
        Assert.False(ProgressAnalytics.RecommendCalories(profile, weights, food.Select(n => n with { At = start }).ToList()).HasEnoughData);
        Assert.False(ProgressAnalytics.RecommendCalories(profile, weights, food.Select(n => n with { At = n.At.AddMonths(-1) }).ToList()).HasEnoughData);
    }

    [Fact]
    public void PairedWeightsCountTwiceAndBodyweightIsUnitNeutral()
    {
        PoolExercise exercise = new("bench_press", "Другое название", 1, 10, RepsByStage: [10], PerDumbbell: true);
        ExercisePlan plan = TrainingProgression.Resolve(exercise, new());
        SetInput set = new(Guid.NewGuid(), plan.Id, 10, 10, false, false, false);
        WorkoutDocument workout = new(Guid.NewGuid(), Guid.Empty, 0, new(Guid.NewGuid(), "А", [plan]),
            DateTimeOffset.Now, DateTimeOffset.Now, [set], 1);
        Assert.Equal(200, ProgressAnalytics.WorkingVolume(workout, "kg"));
        Assert.Contains(ProgressAnalytics.MuscleDistribution([workout], DateTime.Today, DateTime.Today), m => m.MuscleGroup == "Грудь");
        workout.Plan.Exercises[0] = plan with { LoadUnit = "bodyweight" };
        Assert.Equal(10, ProgressAnalytics.WeightIn(workout, set, "lb"));
    }
}
