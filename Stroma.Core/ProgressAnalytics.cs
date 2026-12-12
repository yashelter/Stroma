using System.Text.RegularExpressions;

namespace Stroma.Core;

public static class ProgressAnalytics
{
    private const decimal KILOGRAMS_PER_POUND = 0.45359237m;
    private static readonly Regex MuscleGroupSplitter = new(@"\s*(?:,|\bи\b)\s*", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static decimal ConvertMass(decimal weight, string from, string to) => (from, to) switch
    {
        ("lb", "kg") => weight * KILOGRAMS_PER_POUND,
        ("kg", "lb") => weight / KILOGRAMS_PER_POUND,
        _ => weight
    };

    public static decimal? ConvertMass(decimal? weight, string from, string to) =>
        weight.HasValue ? ConvertMass(weight.Value, from, to) : null;

    public static decimal WeightIn(WorkoutDocument workout, SetInput set, string unit)
    {
        ExercisePlan? plan = workout.Plan.Exercises.Find(e => e.Id == set.ExerciseId);
        return plan?.ProgressRevision.HasValue == true ? ConvertMass(set.Weight, plan.LoadUnit, unit) : set.Weight;
    }

    public static decimal WorkingVolume(WorkoutDocument workout, string unit)
    {
        HashSet<Guid> paired = workout.Plan.Exercises.Where(e => e.PerDumbbell).Select(e => e.Id).ToHashSet();
        return workout.Sets.Where(s => !s.Warmup)
            .Sum(s => WeightIn(workout, s, unit) * s.Reps * (paired.Contains(s.ExerciseId) ? 2 : 1));
    }

    public static IReadOnlyList<ChartPoint> Measurements(IReadOnlyCollection<MeasurementInput> measurements, bool weight, DateTime from, DateTime to, string unit = "kg")
    {
        return measurements.Where(item => item.At.ToLocalTime().Date >= from.Date && item.At.ToLocalTime().Date <= to.Date)
            .OrderBy(item => item.At)
            .Where(item => (weight ? item.Weight : item.Waist).HasValue)
            .Select(item => new ChartPoint(item.At, (weight ? ConvertMass(item.Weight, "kg", unit) : item.Waist)!.Value))
            .ToList();
    }

    public static IReadOnlyList<ChartPoint> MeasurementField(
        IReadOnlyCollection<MeasurementInput> measurements,
        Func<MeasurementInput, decimal?> selector,
        DateTime from,
        DateTime to)
    {
        return measurements.Where(item => item.At.ToLocalTime().Date >= from.Date && item.At.ToLocalTime().Date <= to.Date)
            .OrderBy(item => item.At)
            .Where(item => selector(item).HasValue)
            .Select(item => new ChartPoint(item.At, selector(item)!.Value))
            .ToList();
    }

    public static decimal? WaistToHeightRatio(decimal? waistCm, decimal? heightCm)
    {
        if (waistCm is not > 0 || heightCm is not > 0) { return null; }
        return Math.Round(waistCm.Value / heightCm.Value, 3);
    }

    public static decimal? SwimmingPacePer100m(int minutes, decimal? distanceMeters)
    {
        if (minutes <= 0 || distanceMeters is not > 0) { return null; }
        return Math.Round(minutes * 100m / distanceMeters.Value, 2);
    }

    public static IReadOnlyList<ChartPoint> RollingWeight(IReadOnlyCollection<MeasurementInput> measurements, DateTime from, DateTime to, string unit = "kg")
    {
        List<(DateTime Day, decimal Weight)> daily = measurements.Where(item => item.Weight.HasValue)
            .GroupBy(item => item.At.ToLocalTime().Date)
            .Select(group => (group.Key, group.Average(item => item.Weight!.Value)))
            .OrderBy(item => item.Key)
            .ToList();
        List<ChartPoint> result = new();
        foreach ((DateTime day, decimal weight) in daily)
        {
            if (day < from.Date || day > to.Date) { continue; }
            DateTime start = day.AddDays(-Math.Min(6, (day - DateTime.MinValue).Days));
            decimal average = daily.Where(item => item.Day >= start && item.Day <= day).Average(item => item.Weight);
            result.Add(new(CalendarPoint(day), ConvertMass(average, "kg", unit)));
        }
        return result;
    }

    private static DateTimeOffset CalendarPoint(DateTime day) =>
        new(DateTime.SpecifyKind(day, DateTimeKind.Unspecified), TimeZoneInfo.Local.GetUtcOffset(day));

    public static IReadOnlyList<ChartPoint> WeeklyWorkingVolume(IReadOnlyCollection<WorkoutDocument> workouts, DateTime from, DateTime to, string unit = "kg")
    {
        if (from.Date > to.Date) { return Array.Empty<ChartPoint>(); }
        DateTime firstWeek = from.Date.AddDays(-Math.Min(((int)from.DayOfWeek + 6) % 7, (from.Date - DateTime.MinValue).Days));
        DateTime lastWeek = to.Date.AddDays(-Math.Min(((int)to.DayOfWeek + 6) % 7, (to.Date - DateTime.MinValue).Days));
        return workouts.Where(workout => workout.CompletedAt.HasValue && workout.Sets.Any(set => !set.Warmup))
            .GroupBy(workout => { DateTime date = workout.StartedAt.ToLocalTime().Date; return date.AddDays(-Math.Min(((int)date.DayOfWeek + 6) % 7, (date - DateTime.MinValue).Days)); })
            .Where(group => group.Key >= firstWeek && group.Key <= lastWeek)
            .OrderBy(group => group.Key)
            .Select(group => new ChartPoint(CalendarPoint(group.Key), group.Sum(workout => WorkingVolume(workout, unit))))
            .ToList();
    }

    public static IReadOnlyList<ChartPoint> EstimatedOneRepMax(IReadOnlyCollection<WorkoutDocument> workouts, string exercise,
        DateTime from, DateTime to, bool byKey = false, string unit = "kg", LegacyExerciseKeys? legacyKeys = null)
    {
        List<ChartPoint> result = new();
        foreach (WorkoutDocument workout in workouts.Where(item => item.CompletedAt.HasValue && item.StartedAt.ToLocalTime().Date >= from.Date && item.StartedAt.ToLocalTime().Date <= to.Date).OrderBy(item => item.StartedAt))
        {
            HashSet<Guid> exercises = workout.Plan.Exercises.Where(item => string.Equals(
                byKey ? TrainingMigration.HistoryKey(workout, item, legacyKeys) : item.Name, exercise, StringComparison.OrdinalIgnoreCase))
                .Select(item => item.Id).ToHashSet();
            List<SetInput> sets = workout.Sets.Where(item => exercises.Contains(item.ExerciseId) && !item.Warmup && item.Weight > 0 && item.Reps is > 0 and <= 30).ToList();
            if (sets.Count == 0) { continue; }
            result.Add(new(workout.StartedAt, sets.Max(item => item.Reps == 1 ? WeightIn(workout, item, unit) : Math.Round(WeightIn(workout, item, unit) * (1m + item.Reps / 30m), 1))));
        }
        return result;
    }

    public static IReadOnlyList<MuscleVolumeStat> MuscleDistribution(
        IReadOnlyCollection<WorkoutDocument> workouts,
        DateTime from,
        DateTime to,
        IEnumerable<ExerciseInfo>? customExercises = null)
    {
        Dictionary<string, (int Direct, int Indirect)> counts = new(StringComparer.OrdinalIgnoreCase);

        void Add(string? rawGroups, int sets, bool direct)
        {
            if (string.IsNullOrWhiteSpace(rawGroups)) { return; }
            foreach (string rawPart in MuscleGroupSplitter.Split(rawGroups))
            {
                string part = rawPart.Trim();
                if (part.Length == 0) { continue; }
                string group = char.ToUpperInvariant(part[0]) + part[1..];
                counts.TryGetValue(group, out (int Direct, int Indirect) current);
                counts[group] = direct ? (current.Direct + sets, current.Indirect) : (current.Direct, current.Indirect + sets);
            }
        }

        foreach (WorkoutDocument workout in workouts.Where(w => w.CompletedAt.HasValue && w.StartedAt.ToLocalTime().Date >= from.Date && w.StartedAt.ToLocalTime().Date <= to.Date))
        {
            foreach (IGrouping<Guid, SetInput> byEx in workout.Sets.Where(s => !s.Warmup).GroupBy(s => s.ExerciseId))
            {
                ExercisePlan? plan = workout.Plan.Exercises.FirstOrDefault(e => e.Id == byEx.Key);
                if (plan == null) { continue; }
                ExerciseInfo info = ExerciseCatalog.Find(plan.Name, customExercises, plan.CanonicalKey);
                int setCount = byEx.Count();
                Add(string.IsNullOrWhiteSpace(plan.Muscles) ? info.Muscles : plan.Muscles, setCount, direct: true);
                Add(info.SecondaryMuscles, setCount, direct: false);
            }
        }

        return counts.Select(kv => new MuscleVolumeStat(kv.Key, kv.Value.Direct, kv.Value.Indirect))
            .OrderByDescending(x => x.DirectSets + x.IndirectSets)
            .ToList();
    }

    public static IReadOnlyList<MuscleVolumeStat> CurrentWeekMuscleDistribution(
        IReadOnlyCollection<WorkoutDocument> workouts,
        DateTime? referenceDate = null,
        IEnumerable<ExerciseInfo>? customExercises = null)
    {
        DateTime today = (referenceDate ?? DateTime.Today).Date;
        DateTime weekStart = today.AddDays(-Math.Min(((int)today.DayOfWeek + 6) % 7, (today - DateTime.MinValue).Days));
        DateTime weekEnd = weekStart.AddDays(6);
        return MuscleDistribution(workouts, weekStart, weekEnd, customExercises);
    }

    public static IReadOnlyList<WeeklyMuscleVolumeStat> WeeklyAverageMuscleDistribution(
        IReadOnlyCollection<WorkoutDocument> workouts,
        DateTime from,
        DateTime to,
        IEnumerable<ExerciseInfo>? customExercises = null)
    {
        IReadOnlyList<MuscleVolumeStat> totals = MuscleDistribution(workouts, from, to, customExercises);
        if (totals.Count == 0)
        {
            return Array.Empty<WeeklyMuscleVolumeStat>();
        }

        DateTime firstWorkoutDate = workouts
            .Where(w => w.CompletedAt.HasValue)
            .Select(w => w.StartedAt.ToLocalTime().Date)
            .Where(d => d >= from.Date && d <= to.Date)
            .DefaultIfEmpty(to.Date)
            .Min();
        DateTime effectiveFrom = from.Date > firstWorkoutDate ? from.Date : firstWorkoutDate;

        int days = Math.Max(1, (to.Date - effectiveFrom).Days + 1);
        decimal weeks = days <= 7 ? 1m : days / 7m;

        return totals.Select(m => new WeeklyMuscleVolumeStat(
            m.MuscleGroup,
            m.DirectSets,
            m.IndirectSets,
            Math.Round(m.DirectSets / weeks, 1),
            Math.Round(m.IndirectSets / weeks, 1))).ToList();
    }

    public static CalorieRecommendation RecommendCalories(
        ProfileInput? profile,
        IReadOnlyCollection<MeasurementInput> measurements,
        IReadOnlyCollection<NutritionInput> nutrition)
    {
        const int WINDOW_DAYS = 28;
        const int MIN_CALORIE_DAYS = 10;
        const int MIN_WEIGHT_DAYS = 4;
        const int MIN_SPAN = 14;
        const int DAYS_PER_WEEK = 7;
        const decimal MAINTENANCE_TOLERANCE = 0.15m;
        const decimal LOSS_THRESHOLD = -0.1m;
        const decimal GAIN_THRESHOLD = 0.05m;
        const decimal MAX_GAIN = 0.5m;
        const int STANDARD_CHANGE = 150;
        const int SMALL_CHANGE = 100;
        const int LOWER_LIMIT = 1200;

        DateTime end = measurements.Where(m => m.Weight > 0).Select(m => m.At.LocalDateTime.Date)
            .Concat(nutrition.Where(n => n.Calories > 0).Select(n => n.At.LocalDateTime.Date))
            .DefaultIfEmpty().Max();
        DateTime start = end.AddDays(-Math.Min(WINDOW_DAYS - 1, (end - DateTime.MinValue).Days));
        List<decimal> dailyCalories = nutrition.Where(n => n.Calories > 0 && n.At.LocalDateTime.Date >= start)
            .GroupBy(n => n.At.LocalDateTime.Date)
            .Select(day => day.Sum(n => (decimal)n.Calories!.Value)).ToList();
        List<MeasurementInput> weights = measurements.Where(m => m.Weight > 0 && m.At.LocalDateTime.Date >= start).ToList();
        IReadOnlyList<ChartPoint> rolling = RollingWeight(weights, start, end);
        if (dailyCalories.Count < MIN_CALORIE_DAYS || rolling.Count < MIN_WEIGHT_DAYS)
        {
            return new(false, null, "За последние 28 дней нужны хотя бы 10 дней с калориями и 4 дня со взвешиваниями.");
        }

        int days = (rolling[^1].At.Date - rolling[0].At.Date).Days;
        if (days < MIN_SPAN)
        {
            return new(false, null, "Между первым и последним взвешиванием должно пройти не меньше 14 дней.");
        }

        decimal avgCalories = dailyCalories.Average();
        decimal change = (rolling[^1].Value - rolling[0].Value) * DAYS_PER_WEEK / days;
        string goal = (profile?.Goal ?? "").ToLowerInvariant();
        int currentTarget = profile?.TargetCalories ?? (int)Math.Round(avgCalories);
        int adjustment;
        if (goal.Contains("похуд") || goal.Contains("сушк") || goal.Contains("композ") || goal.Contains("сниж"))
        {
            adjustment = change > LOSS_THRESHOLD ? -STANDARD_CHANGE : 0;
        }
        else if (goal.Contains("набор") || goal.Contains("гипертроф"))
        {
            adjustment = change < GAIN_THRESHOLD ? STANDARD_CHANGE : change > MAX_GAIN ? -SMALL_CHANGE : 0;
        }
        else
        {
            adjustment = Math.Abs(change) <= MAINTENANCE_TOLERANCE ? 0 : -Math.Sign(change) * SMALL_CHANGE;
        }

        int target = adjustment < 0 ? Math.Min(currentTarget, Math.Max(LOWER_LIMIT, currentTarget + adjustment)) : currentTarget + adjustment;
        string unit = profile?.Units ?? "kg";
        string unitLabel = unit == "lb" ? "фунт." : "кг";
        string action = target == currentTarget ? "Оставьте текущую цель." : $"Можно изменить цель до {target} ккал.";
        return new(true, target, $"Изменение веса {ConvertMass(change, "kg", unit):+0.00;-0.00;0} {unitLabel}/нед при среднем питании {avgCalories:0} ккал. {action}");
    }
}
