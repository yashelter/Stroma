namespace Stroma.Core;

public static class StarterProgram
{
    public static ProgramDocument Create()
    {
        return new(Guid.NewGuid(), "Stroma · возвращение к тренировкам", 1, new()
        {
            Day("Тренировка A",
                Ex("Приседания", 3, 8, 12, canonical: "squat"),
                Ex("Жим лёжа", 3, 8, 12, canonical: "bench_press"),
                Ex("Тяга верхнего блока", 3, 8, 12, canonical: "lat_pulldown"),
                Ex("Разведения гантелей в стороны", 3, 12, 20, step: 1m, rest: 90, canonical: "lateral_raise", perDumbbell: true),
                Ex("Сгибание ног", 2, 10, 15, rest: 90, canonical: "leg_curl")),
            Day("Тренировка B",
                Ex("Румынская тяга", 3, 8, 12, canonical: "rdl"),
                Ex("Наклонный жим гантелей", 3, 8, 12, step: 2m, canonical: "incline_db_press", perDumbbell: true),
                Ex("Горизонтальная тяга", 3, 8, 12, canonical: "seated_row"),
                Ex("Разведения на задние дельты", 3, 12, 20, step: 1m, rest: 90, canonical: "rear_delt_fly", perDumbbell: true),
                Ex("Подъём на носки", 3, 12, 20, rest: 90, canonical: "calf_raise")),
            Day("Тренировка C",
                Ex("Жим ногами", 3, 10, 15, step: 5m, canonical: "leg_press"),
                Ex("Жим лёжа", 3, 8, 12, canonical: "bench_press"),
                Ex("Тяга верхнего блока", 3, 8, 12, canonical: "lat_pulldown"),
                Ex("Разведения гантелей в стороны", 3, 12, 20, step: 1m, rest: 90, canonical: "lateral_raise", perDumbbell: true),
                Ex("Подъём на бицепс", 3, 10, 15, step: 1m, rest: 90, canonical: "arms_alt", perDumbbell: true, alternateWith: "Разгибания на трицепс")),
            Day("Плавание",
                new ExercisePlan(Guid.NewGuid(), "Плавание · 30–45 минут", 1, 30, 45, 0, 1m, 60, ProgressionMode: "duration", TargetDurationSeconds: 1800, DurationStep: 300, CanonicalKey: "swimming", LoadUnit: "time", UseSharedWeight: false)),
            Day("Домашняя зарядка",
                Ex("Dead Bug", 3, 8, 12, rest: 60, canonical: "dead_bug", mode: "reps", loadUnit: "bodyweight"),
                Ex("Обратные скручивания", 3, 8, 12, rest: 60, canonical: "reverse_crunch", mode: "reps", loadUnit: "bodyweight"),
                new ExercisePlan(Guid.NewGuid(), "Планка", 3, 1, 1, 0, 1m, 60, ProgressionMode: "duration", TargetDurationSeconds: 30, DurationStep: 5, CanonicalKey: "plank", LoadUnit: "time"),
                Ex("Ягодичный мостик", 3, 8, 12, rest: 60, canonical: "glute_bridge", mode: "reps", loadUnit: "bodyweight"))
        }, CycleLength: 3, CurrentCycleNumber: 1, MaxExercisesPerWorkout: 5, CreatedAt: DateTimeOffset.UtcNow);
    }

    private static WorkoutPlan Day(string name, params ExercisePlan[] items) =>
        new(Guid.NewGuid(), name, items.ToList());

    private static ExercisePlan Ex(
        string name,
        int sets,
        int min,
        int max,
        decimal step = 2.5m,
        int rest = 120,
        string? canonical = null,
        bool perDumbbell = false,
        string? alternateWith = null,
        string mode = "double",
        string loadUnit = "kg") =>
        new(Guid.NewGuid(), name, sets, min, max, 0, step, rest,
            ProgressionMode: mode,
            CanonicalKey: canonical,
            UseSharedWeight: true,
            PerDumbbell: perDumbbell,
            AlternateWithName: alternateWith,
            LoadUnit: loadUnit);
}
