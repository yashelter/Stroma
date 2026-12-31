using System.Text.Json;
using System.Text.RegularExpressions;

namespace Stroma.Core;

public static class TrainingImport
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public static string ExercisePrompt(TrainingLibrary library) =>
        """
        Подготовь JSON для импорта пула упражнений в Stroma. Корневое поле exercises содержит массив.
        У каждого упражнения укажи key (постоянный уникальный ключ), name, sets, startWeight, step, restSeconds,
        loadUnit (kg, lb, bodyweight или time), mode (cycle, double, manual, duration или distance) и при необходимости notes, perDumbbell, muscles (мышцы через запятую).
        Для manual укажи ровно одно число повторений в repsByStage, например [10].
        Для cycle укажи повторы по ступеням repsByStage, например [12, 10, 8, 6]. Вес растёт на step после каждой ступени.
        Если число рабочих подходов меняется по ступеням, добавь setsByStage, например [2, 3, 3, 4].
        Для каждой ступени укажи одно положительное целое число подходов. Длина setsByStage должна совпадать с длиной repsByStage.
        Если подходов всегда одинаковое число, укажи его в sets и оставь setsByStage равным null. Для других режимов setsByStage не используй.
        Для double укажи minReps и maxReps (например 8 и 12). Вес растёт на step, когда все рабочие подходы достигают maxReps.
        Используй заданные мной стартовые веса. Если вес для упражнения неизвестен, укажи 0.
        Для duration укажи durationSeconds и durationStep в секундах (0 для фиксированного времени).
        Вместо них можно задать intervals, например [{"name":"Планка","seconds":30,"step":5},{"name":"Отдых","seconds":10,"rest":true},{"name":"Боковая","seconds":60,"step":5}]. Для distance укажи distance и distanceStep в метрах.
        Сохрани ключи существующих упражнений. Верни только JSON.
        """ + "\n\n" + JsonSerializer.Serialize(new ExerciseFile(library.Exercises), Options);

    public static string WorkoutPrompt(TrainingLibrary library) =>
        """
        Подготовь JSON для импорта шаблонов тренировок в Stroma. Корневое поле workouts содержит массив.
        У каждого шаблона укажи id (UUID), name и exerciseKeys (ключи существующих упражнений в порядке выполнения).
        При необходимости добавь notes. Сохрани id существующих шаблонов. Верни только JSON.
        Ключи и названия упражнений из пула:
        """ + "\n" + JsonSerializer.Serialize(library.Exercises.Select(e => new { e.Key, e.Name }), Options) +
        "\n\n" + JsonSerializer.Serialize(new WorkoutFile(library.Workouts), Options);

    public static (TrainingLibrary? Library, IReadOnlyList<string> Errors) Parse(string input, TrainingLibrary library, bool exercises, bool resetChanged = false)
    {
        try
        {
            foreach (Match block in Regex.Matches(input, @"`{3}(?:json)?\s*(\{.*?\})\s*`{3}", RegexOptions.IgnoreCase | RegexOptions.Singleline))
            {
                string candidate = block.Groups[1].Value;
                try
                {
                    using JsonDocument document = JsonDocument.Parse(candidate);
                    if (document.RootElement.TryGetProperty(exercises ? "exercises" : "workouts", out _))
                    {
                        input = candidate;
                        break;
                    }
                }
                catch (JsonException)
                {
                    continue;
                }
            }
            int start = input.IndexOf('{');
            int end = input.LastIndexOf('}');
            if (start < 0 || end < start)
            {
                return (null, ["Вставьте JSON для импорта."]);
            }
            string json = input[start..(end + 1)];
            return exercises ? MergeExercises(JsonSerializer.Deserialize<ExerciseFile>(json, Options)?.Exercises, library, resetChanged)
                : MergeWorkouts(JsonSerializer.Deserialize<WorkoutFile>(json, Options)?.Workouts, library);
        }
        catch (JsonException)
        {
            return (null, ["Проверьте синтаксис JSON и типы полей."]);
        }
    }

    public static (TrainingLibrary? Library, IReadOnlyList<string> Errors) MergeExercises(
        IReadOnlyList<PoolExercise>? imported, TrainingLibrary library, bool resetChanged = false)
    {
        if (imported == null || imported.Count == 0)
        {
            return (null, ["Укажите хотя бы одно упражнение в exercises."]);
        }
        Dictionary<string, PoolExercise> byKey = library.Exercises.ToDictionary(e => e.Key);
        Dictionary<string, ExerciseProgress> progress = new(library.Progress);
        HashSet<string> seen = new();
        List<string> errors = new();
        foreach (PoolExercise item in imported)
        {
            if (item == null || string.IsNullOrWhiteSpace(item.Key) || string.IsNullOrWhiteSpace(item.Name))
            {
                errors.Add("Для каждого упражнения нужны ключ и название.");
                continue;
            }
            PoolExercise exercise = item with { Key = Normalize(item.Key), Name = item.Name.Trim() };
            if (!seen.Add(exercise.Key))
            {
                errors.Add($"Ключ «{exercise.Key}» встречается несколько раз.");
                continue;
            }
            if (exercise.Intervals is { } blocks && TimedInterval.Valid(blocks))
            {
                exercise = exercise with { DurationSeconds = TimedInterval.Work(blocks), DurationStep = blocks.Sum(b => b.Step) };
            }
            if (!IsValid(exercise))
            {
                errors.Add($"«{exercise.Name}»: проверьте параметры нагрузки, подходов и ступеней.");
                continue;
            }
            if (byKey.TryGetValue(exercise.Key, out PoolExercise? existing) && !SameSettings(existing, exercise))
            {
                if (!resetChanged && HasProgress(existing, library.ProgressFor(existing.Key)))
                {
                    errors.Add($"«{exercise.Name}»: параметры цикла изменились. Подтвердите сброс прогресса.");
                    continue;
                }
                progress[exercise.Key] = new ExerciseProgress(Revision: library.ProgressFor(exercise.Key).Revision + 1);
            }
            byKey[exercise.Key] = exercise;
        }
        return errors.Count == 0 ? (library with { Exercises = byKey.Values.ToList(), Progress = progress }, errors) : (null, errors);
    }

    public static (TrainingLibrary? Library, IReadOnlyList<string> Errors) MergeWorkouts(
        IReadOnlyList<WorkoutTemplate>? imported, TrainingLibrary library)
    {
        if (imported == null || imported.Count == 0)
        {
            return (null, ["Укажите хотя бы один шаблон в workouts."]);
        }
        Dictionary<Guid, WorkoutTemplate> byId = library.Workouts.ToDictionary(w => w.Id);
        HashSet<Guid> seen = new();
        HashSet<string> keys = library.Exercises.Select(e => e.Key).ToHashSet();
        List<string> errors = new();
        foreach (WorkoutTemplate workout in imported)
        {
            if (workout == null || workout.Id == Guid.Empty || string.IsNullOrWhiteSpace(workout.Name) ||
                !seen.Add(workout.Id) || workout.ExerciseKeys is not { Count: > 0 } || workout.ExerciseKeys.Any(string.IsNullOrWhiteSpace))
            {
                errors.Add("Для каждого шаблона нужны уникальный ID, название и непустой список ключей.");
                continue;
            }
            List<string> normalized = workout.ExerciseKeys.Select(Normalize).ToList();
            if (normalized.Distinct().Count() != normalized.Count)
            {
                errors.Add($"«{workout.Name}»: ключ упражнения повторяется.");
            }
            foreach (string key in normalized.Where(key => !keys.Contains(key)))
            {
                errors.Add($"«{workout.Name}»: в пуле нет упражнения «{key}».");
            }
            byId[workout.Id] = workout with { Name = workout.Name.Trim(), ExerciseKeys = normalized };
        }
        return errors.Count == 0 ? (library with { Workouts = byId.Values.ToList() }, errors) : (null, errors);
    }

    internal static bool IsValid(PoolExercise exercise)
    {
        if (exercise.Sets <= 0 || exercise.StartWeight < 0 || exercise.RestSeconds < 0 ||
            exercise.Intervals is { } blocks && (exercise.Mode != TrainingProgression.DURATION || !TimedInterval.Valid(blocks) ||
                exercise.DurationSeconds != TimedInterval.Work(blocks) || exercise.DurationStep != blocks.Sum(b => b.Step)) ||
            exercise.LoadUnit is not ("kg" or "lb" or "bodyweight" or "time") ||
            exercise.RepsByStage?.Any(reps => reps <= 0) == true ||
            exercise.SetsByStage is { } sets && (exercise.Mode != TrainingProgression.CYCLE ||
                sets.Count != exercise.RepsByStage?.Count || sets.Any(count => count <= 0)))
        {
            return false;
        }
        return exercise.Mode switch
        {
            TrainingProgression.MANUAL => exercise.RepsByStage is { Count: 1 },
            TrainingProgression.CYCLE => exercise.Step > 0 && exercise.RepsByStage is { Count: > 0 } reps &&
                reps.Zip(reps.Skip(1)).All(pair => pair.First >= pair.Second),
            TrainingProgression.DOUBLE => exercise.Step > 0 && exercise.MinReps > 0 && exercise.MaxReps >= exercise.MinReps,
            TrainingProgression.DURATION => exercise.DurationSeconds > 0 && exercise.DurationStep >= 0,
            TrainingProgression.DISTANCE => exercise.Distance > 0 && exercise.DistanceStep > 0,
            _ => false
        };
    }

    public static bool NeedsReset(TrainingLibrary library, PoolExercise exercise)
    {
        PoolExercise? existing = library.Exercises.Find(item => item.Key == exercise.Key);
        return existing != null && !SameSettings(existing, exercise) && HasProgress(existing, library.ProgressFor(existing.Key));
    }

    private static bool HasProgress(PoolExercise exercise, ExerciseProgress progress) =>
        (exercise.StartWeight > 0 || exercise.LoadUnit == "bodyweight" || progress.WorkingWeight.HasValue ||
            exercise.Mode is TrainingProgression.DURATION or TrainingProgression.DISTANCE) &&
        progress != new ExerciseProgress(Revision: progress.Revision);

    public static bool SameSettings(PoolExercise left, PoolExercise right)
    {
        if (left.Mode == TrainingProgression.DURATION && right.Mode == TrainingProgression.DURATION)
        {
            return left.Sets == right.Sets && left.DurationSeconds == right.DurationSeconds &&
                left.DurationStep == right.DurationStep && (left.Intervals ?? []).SequenceEqual(right.Intervals ?? []);
        }
        return (left with
        {
            Name = right.Name,
            Muscles = right.Muscles,
            Notes = right.Notes,
            RestSeconds = right.RestSeconds,
            Intervals = right.Intervals,
            RepsByStage = right.RepsByStage,
            Sets = right.Sets,
            SetsByStage = right.SetsByStage
        }) == right &&
        (left.Mode == TrainingProgression.CYCLE ? left.CycleSets().SequenceEqual(right.CycleSets()) : left.Sets == right.Sets) &&
        (left.Mode is TrainingProgression.DOUBLE or TrainingProgression.DURATION or TrainingProgression.DISTANCE ||
            (left.RepsByStage ?? []).SequenceEqual(right.RepsByStage ?? []));
    }

    private static string Normalize(string key) => key.Trim().ToLowerInvariant();

    private sealed record ExerciseFile(List<PoolExercise> Exercises);
    private sealed record WorkoutFile(List<WorkoutTemplate> Workouts);
}
