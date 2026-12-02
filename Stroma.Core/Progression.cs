namespace Stroma.Core;

public static class Progression
{
    public static decimal StartingWeight(decimal reference, decimal coefficient, decimal step)
    {
        if (reference < 0 || coefficient < 0 || step <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(step));
        }
        return Math.Floor(reference * coefficient / step) * step;
    }

    public static Recommendation Recommend(ExercisePlan plan, IReadOnlyCollection<SetInput> sets, IReadOnlyCollection<SetInput>? previousSets = null)
    {
        List<SetInput> working = sets.Where(s => !s.Warmup && s.ExerciseId == plan.Id).ToList();
        if (working.Any(s => s.Pain || s.TechniqueIssue))
        {
            return new(plan.Weight, "Боль или нарушение техники: оцените упражнение перед повышением нагрузки.", true);
        }
        if (plan.ProgressionMode == "manual")
        {
            return new(plan.Weight, "Ручной режим: выберите следующую нагрузку самостоятельно.");
        }
        if (working.Count < plan.Sets || working.Any(s => !s.Rir.HasValue))
        {
            return new(plan.Weight, "Недостаточно данных для повышения.");
        }
        if (working.Select(s => s.Weight).Distinct().Count() != 1 || working.Any(s => s.Weight != plan.Weight))
        {
            return new(plan.Weight, "Разные веса подходов: необходима ручная оценка.", true);
        }
        if (previousSets != null && (plan.ProgressionMode is "double" or "fixed" or "percent"))
        {
            List<SetInput> previous = previousSets.Where(s => !s.Warmup && s.ExerciseId == plan.Id).ToList();
            if (previous.Count >= plan.Sets && previous.All(s => s.Weight == plan.Weight && !s.Pain && !s.TechniqueIssue) && previous.Any(s => s.Reps < plan.MinReps) && working.Any(s => s.Reps < plan.MinReps))
            {
                return new(Math.Max(0, plan.Weight - plan.Step), "Два занятия подряд не достигнута нижняя граница повторений; предлагаем снизить вес на один шаг.");
            }
        }
        if (!plan.IncreaseAllowed)
        {
            return new(plan.Weight, "Повышение отключено на этапе адаптации.");
        }
        if (plan.ProgressionMode == "wave")
        {
            if (plan.WaveBaseWeight is not > 0 || plan.WavePercentages == null || plan.WavePercentages.Count == 0 || plan.WaveIndex < 0 || plan.WaveIndex >= plan.WavePercentages.Count || plan.WavePercentages.Any(value => value <= 0) || plan.Step <= 0) { return new(plan.Weight, "Проверьте параметры волнообразной прогрессии.", true); }
            if (working.Any(s => s.Reps < plan.MinReps || s.Rir < (plan.TargetRir ?? 0))) { return new(plan.Weight, "Оставляем фазу волны: условия пока не выполнены."); }
            int nextIndex = (plan.WaveIndex + 1) % plan.WavePercentages.Count;
            decimal target = Math.Floor(plan.WaveBaseWeight.Value * plan.WavePercentages[nextIndex] / 100 / plan.Step) * plan.Step;
            return new(target, $"Следующий шаг волны: {plan.WavePercentages[nextIndex]}% базового веса с округлением вниз.", WaveIndex: nextIndex);
        }
        if (plan.ProgressionMode == "duration")
        {
            if (plan.TargetDurationSeconds is not > 0 || plan.DurationStep <= 0 || working.Any(s => !s.DurationSeconds.HasValue)) { return new(plan.Weight, "Недостаточно данных о длительности."); }
            if (working.Any(s => s.DurationSeconds < plan.TargetDurationSeconds || s.Rir < (plan.TargetRir ?? 0))) { return new(plan.Weight, "Оставляем длительность: условия повышения пока не выполнены."); }
            if (plan.TargetDurationSeconds > int.MaxValue - plan.DurationStep) { return new(plan.Weight, "Следующая длительность выходит за допустимый диапазон.", true); }
            return new(plan.Weight, "Увеличиваем длительность на установленный шаг.", DurationSeconds: plan.TargetDurationSeconds + plan.DurationStep);
        }
        if (plan.ProgressionMode == "distance")
        {
            if (plan.TargetDistance is not > 0 || plan.DistanceStep <= 0 || working.Any(s => !s.Distance.HasValue)) { return new(plan.Weight, "Недостаточно данных о дистанции."); }
            if (working.Any(s => s.Distance < plan.TargetDistance || s.Rir < (plan.TargetRir ?? 0))) { return new(plan.Weight, "Оставляем дистанцию: условия повышения пока не выполнены."); }
            return new(plan.Weight, "Увеличиваем дистанцию на установленный шаг.", Distance: plan.TargetDistance + plan.DistanceStep);
        }
        if (plan.ProgressionMode is "reps" or "sets")
        {
            if (working.Any(s => s.Reps < plan.MinReps || s.Rir < (plan.TargetRir ?? 0))) { return new(plan.Weight, "Оставляем параметры: условия повышения пока не выполнены."); }
            if (plan.ProgressionMode == "reps")
            {
                int next = plan.MinReps < plan.MaxReps ? plan.MinReps + 1 : plan.MinReps;
                return next > plan.MinReps ? new(plan.Weight, "Повышаем целевое число повторений на одно.", Reps: next) : new(plan.Weight, "Верхняя граница повторений уже достигнута.");
            }
            if (plan.MaxSets < plan.Sets) { return new(plan.Weight, "Проверьте максимальное число подходов.", true); }
            int nextSets = plan.Sets < plan.MaxSets ? plan.Sets + 1 : plan.Sets;
            return nextSets > plan.Sets ? new(plan.Weight, "Добавляем один рабочий подход.", Sets: nextSets) : new(plan.Weight, "Максимальное число подходов уже достигнуто.");
        }
        if (plan.ProgressionMode is "fixed" or "percent")
        {
            if (working.Any(s => s.Reps < plan.MinReps || s.Rir < (plan.TargetRir ?? 0)))
            {
                return new(plan.Weight, "Оставляем вес: условия повышения пока не выполнены.");
            }
            if (plan.ProgressionMode == "fixed") { return new(plan.Weight + plan.Step, "Все рабочие подходы выполнены; повышаем вес на установленный шаг."); }
            if (plan.ProgressionPercent <= 0 || plan.Step <= 0) { return new(plan.Weight, "Проверьте процент и шаг нагрузки.", true); }
            decimal target = Math.Floor(plan.Weight * (1 + plan.ProgressionPercent / 100) / plan.Step) * plan.Step;
            return target > plan.Weight ? new(target, $"Повышение на {plan.ProgressionPercent}% округлено вниз до доступного шага.") : new(plan.Weight, "Процентное повышение меньше доступного шага.");
        }
        if (plan.ProgressionMode != "double") { return new(plan.Weight, "Этот режим требует ручной оценки.", true); }
        if (working.Any(s => s.Reps < plan.MaxReps || s.Rir < (plan.TargetRir ?? 0)))
        {
            return new(plan.Weight, "Оставляем вес: условия повышения пока не выполнены.");
        }
        return new(plan.Weight + plan.Step, $"Все подходы достигли {plan.MaxReps} повторений с достаточным RIR.");
    }
}
