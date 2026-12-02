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
        WorkoutDocument done = new(Guid.NewGuid(), Guid.NewGuid(), 1, plan, start, start.AddHours(1), new() { new(Guid.NewGuid(), exerciseId, 20, 10, null, false, false, false), new(Guid.NewGuid(), exerciseId, 10, 10, null, true, false, false) }, 1);
        WorkoutDocument incomplete = done with { Id = Guid.NewGuid(), StartedAt = start.AddDays(7), CompletedAt = null };
        WorkoutDocument warmupOnly = done with { Id = Guid.NewGuid(), StartedAt = start.AddDays(14), Sets = new() { new(Guid.NewGuid(), exerciseId, 10, 10, null, true, false, false) } };
        IReadOnlyList<ChartPoint> points = ProgressAnalytics.WeeklyWorkingVolume(new[] { done, incomplete, warmupOnly }, localDay.Date, localDay.Date.AddDays(20));
        Assert.Single(points); Assert.Equal(200m, points[0].Value); Assert.Equal(localDay.Date, points[0].At.LocalDateTime.Date);
    }
    [Fact]
    public void WeeklyVolumeIncludesWholeWeeksIntersectingPeriod()
    {
        DateTime localDay = new(2026, 5, 4, 12, 0, 0, DateTimeKind.Local); DateTimeOffset start = new(localDay); Guid exerciseId = Guid.NewGuid();
        WorkoutDocument workout = new(Guid.NewGuid(), Guid.NewGuid(), 1, new(Guid.NewGuid(), "A", new()), start, start.AddHours(1), new() { new(Guid.NewGuid(), exerciseId, 20, 10, null, false, false, false) }, 1);
        IReadOnlyList<ChartPoint> points = ProgressAnalytics.WeeklyWorkingVolume(new[] { workout }, localDay.Date.AddDays(2), localDay.Date.AddDays(3));
        Assert.Single(points); Assert.Equal(200m, points[0].Value);
    }
    [Fact]
    public void EstimatedMaximumUsesOnlyRecordedWorkingSets()
    {
        DateTime localDay = new(2026, 5, 4, 12, 0, 0, DateTimeKind.Local); DateTimeOffset start = new(localDay); Guid exerciseId = Guid.NewGuid();
        ExercisePlan exercise = new(exerciseId, "Жим", 1, 8, 12, 30, 2.5m, 2, 120);
        WorkoutDocument workout = new(Guid.NewGuid(), Guid.NewGuid(), 1, new(Guid.NewGuid(), "A", new() { exercise }), start, start.AddHours(1), new() { new(Guid.NewGuid(), exerciseId, 30, 10, null, false, false, false), new(Guid.NewGuid(), exerciseId, 100, 1, null, true, false, false) }, 1);
        IReadOnlyList<ChartPoint> points = ProgressAnalytics.EstimatedOneRepMax(new[] { workout }, "Жим", localDay.Date, localDay.Date);
        Assert.Single(points); Assert.Equal(40m, points[0].Value);
    }
    [Fact]
    public void OneRepetitionUsesRecordedWeightAsMaximum()
    {
        DateTime localDay = new(2026, 5, 4, 12, 0, 0, DateTimeKind.Local); DateTimeOffset start = new(localDay); Guid exerciseId = Guid.NewGuid();
        ExercisePlan exercise = new(exerciseId, "Жим", 1, 1, 1, 100, 2.5m, 1, 120);
        WorkoutDocument workout = new(Guid.NewGuid(), Guid.NewGuid(), 1, new(Guid.NewGuid(), "A", new() { exercise }), start, start.AddHours(1), new() { new(Guid.NewGuid(), exerciseId, 100, 1, null, false, false, false) }, 1);
        IReadOnlyList<ChartPoint> points = ProgressAnalytics.EstimatedOneRepMax(new[] { workout }, "Жим", localDay.Date, localDay.Date);
        Assert.Single(points); Assert.Equal(100m, points[0].Value);
    }
}
