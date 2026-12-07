using System.Text.RegularExpressions;

namespace Stroma.Core;

public static class ProgressAnalytics
{
    private const decimal KILOGRAMS_PER_POUND = 0.45359237m;
    private static readonly Regex MuscleGroupSplitter = new(@"\s*(?:,|\bи\b)\s*", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static decimal WeightIn(WorkoutDocument workout, SetInput set, string unit)
    {
        ExercisePlan? plan = workout.Plan.Exercises.Find(e => e.Id == set.ExerciseId);
        if (plan?.ProgressRevision.HasValue != true)
        {
            return set.Weight;
        }
        if (plan.LoadUnit == "lb" && unit == "kg")
        {
            return set.Weight * KILOGRAMS_PER_POUND;
        }
        return plan.LoadUnit != "lb" && unit == "lb" ? set.Weight / KILOGRAMS_PER_POUND : set.Weight;
    }

    public static decimal WorkingVolume(WorkoutDocument workout, string unit) =>
        workout.Sets.Where(s => !s.Warmup).Sum(s => WeightIn(workout, s, unit) * s.Reps);

    public static IReadOnlyList<ChartPoint> Measurements(IReadOnlyCollection<MeasurementInput> measurements, bool weight, DateTime from, DateTime to)
    {
        return measurements.Where(item => item.At.ToLocalTime().Date >= from.Date && item.At.ToLocalTime().Date <= to.Date)
            .OrderBy(item => item.At)
            .Where(item => (weight ? item.Weight : item.Waist).HasValue)
            .Select(item => new ChartPoint(item.At, (weight ? item.Weight : item.Waist)!.Value))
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

    public static IReadOnlyList<ChartPoint> RollingWeight(IReadOnlyCollection<MeasurementInput> measurements, DateTime from, DateTime to)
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
            result.Add(new(new DateTimeOffset(day), average));
        }
        return result;
    }

    public static IReadOnlyList<ChartPoint> WeeklyWorkingVolume(IReadOnlyCollection<WorkoutDocument> workouts, DateTime from, DateTime to, string unit = "kg")
    {
        if (from.Date > to.Date) { return Array.Empty<ChartPoint>(); }
        DateTime firstWeek = from.Date.AddDays(-Math.Min(((int)from.DayOfWeek + 6) % 7, (from.Date - DateTime.MinValue).Days));
        DateTime lastWeek = to.Date.AddDays(-Math.Min(((int)to.DayOfWeek + 6) % 7, (to.Date - DateTime.MinValue).Days));
        return workouts.Where(workout => workout.CompletedAt.HasValue && workout.Sets.Any(set => !set.Warmup))
            .GroupBy(workout => { DateTime date = workout.StartedAt.ToLocalTime().Date; return date.AddDays(-Math.Min(((int)date.DayOfWeek + 6) % 7, (date - DateTime.MinValue).Days)); })
            .Where(group => group.Key >= firstWeek && group.Key <= lastWeek)
            .OrderBy(group => group.Key)
            .Select(group => new ChartPoint(new DateTimeOffset(group.Key), group.Sum(workout => WorkingVolume(workout, unit))))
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
                ExerciseInfo info = ExerciseCatalog.Find(plan.Name, customExercises);
                int setCount = byEx.Count();
                Add(info.Muscles, setCount, direct: true);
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
        List<NutritionInput> validNutrition = nutrition.Where(n => n.Calories is > 0).OrderBy(n => n.At).ToList();
        List<MeasurementInput> validWeights = measurements.Where(m => m.Weight is > 0).OrderBy(m => m.At).ToList();

        if (validNutrition.Count < 10 || validWeights.Count < 4)
        {
            return new(false, null, "Недостаточно данных: нужно минимум 10 записей калорийности и 4 взвешивания за 2+ недели.");
        }

        DateTimeOffset firstDay = validWeights.First().At;
        DateTimeOffset lastDay = validWeights.Last().At;
        if ((lastDay - firstDay).TotalDays < 14)
        {
            return new(false, null, "Период наблюдений меньше 14 дней — ранняя корректировка не рекомендуется.");
        }

        decimal avgCalories = (decimal)validNutrition.TakeLast(14).Average(n => n.Calories!.Value);
        IReadOnlyList<ChartPoint> rolling = RollingWeight(validWeights, firstDay.LocalDateTime.Date, lastDay.LocalDateTime.Date);
        if (rolling.Count < 2)
        {
            return new(false, null, "Недостаточно точек скользящего среднего веса.");
        }

        decimal weightDeltaPerWeek = (rolling[^1].Value - rolling[0].Value) / Math.Max(1m, (decimal)(lastDay - firstDay).TotalDays / 7m);
        string goal = (profile?.Goal ?? "").ToLowerInvariant();
        int currentTarget = profile?.TargetCalories ?? (int)Math.Round(avgCalories);

        if (goal.Contains("похуд") || goal.Contains("сушк") || goal.Contains("композ"))
        {
            if (weightDeltaPerWeek > -0.1m)
            {
                return new(true, Math.Max(1200, currentTarget - 150), $"Средний вес меняется медленно ({weightDeltaPerWeek:+0.00;-0.00;0} кг/нед) при ~{avgCalories:0} ккал. Можно снизить цель на 150 ккал.");
            }
            return new(true, currentTarget, $"Темп снижения веса оптимальный ({weightDeltaPerWeek:0.00} кг/нед). Менять калорийность не нужно.");
        }

        if (weightDeltaPerWeek < 0.05m)
        {
            return new(true, currentTarget + 150, $"Средний вес не растёт ({weightDeltaPerWeek:+0.00;-0.00;0} кг/нед) при ~{avgCalories:0} ккал. Можно добавить 150 ккал.");
        }
        if (weightDeltaPerWeek > 0.5m)
        {
            return new(true, Math.Max(1500, currentTarget - 100), $"Вес растёт слишком быстро ({weightDeltaPerWeek:+0.00} кг/нед). Рекомендуем умеренное снижение на 100 ккал.");
        }
        return new(true, currentTarget, $"Темп набора оптимальный ({weightDeltaPerWeek:+0.00} кг/нед). Текущая калорийность подходит.");
    }
}
