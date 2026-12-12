using System.Text.Json;
using System.Text.RegularExpressions;

namespace Stroma.Core.Legacy;

// Retained for compatibility with the original ProgramDocument format.

public static class AiProgramCodec
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public static string ExportProgramWithInstructions(ProgramDocument? currentProgram, ProfileInput? profile)
    {
        string programJson = currentProgram != null
            ? JsonSerializer.Serialize(currentProgram, JsonOptions)
            : JsonSerializer.Serialize(StarterProgram.Create(), JsonOptions);

        string goal = string.IsNullOrWhiteSpace(profile?.Goal) ? "гипертрофия" : profile!.Goal;
        string equipment = string.IsNullOrWhiteSpace(profile?.Equipment) ? "тренажёрный зал" : profile!.Equipment!;
        string limitations = string.IsNullOrWhiteSpace(profile?.Limitations) ? "нет" : profile!.Limitations!;

        return
$@"Я использую тренировочное приложение Stroma. Мне нужно создать или обновить программу тренировок.

Мои параметры:
- Цель: {goal}
- Оборудование: {equipment}
- Ограничения: {limitations}

Формат JSON программы (строго соблюдай названия полей):
- ProgramDocument: {{ ""id"": guid, ""name"": string, ""version"": int, ""cycleLength"": int (число силовых дней в цикле), ""currentCycleNumber"": int, ""maxExercisesPerWorkout"": int|null, ""workouts"": WorkoutPlan[] }}
- WorkoutPlan: {{ ""id"": guid, ""name"": string, ""notes"": string|null, ""estimatedMinutes"": int, ""exercises"": ExercisePlan[] }}
- ExercisePlan:
  - ""id"": guid
  - ""name"": string
  - ""canonicalKey"": string (одинаковый ключ для одного и того же упражнения в разных днях, чтобы рабочий вес был общим по циклу, например ""bench_press"")
  - ""useSharedWeight"": bool (true — общий вес в цикле; false — отдельный вес для этого дня)
  - ""perDumbbell"": bool (true — если вес указывается за одну гантель)
  - ""alternateWithName"": string|null (название упражнения для чередования по чётным циклам, например ""Разгибания на трицепс"")
  - ""supersetGroup"": string|null (например ""A"" для суперсета)
  - ""sets"": int (> 0), ""minReps"": int (> 0), ""maxReps"": int (>= minReps)
  - ""weight"": decimal (>= 0), ""step"": decimal (> 0)
  - ""restSeconds"": int (>= 0)
  - ""progressionMode"": ""double"" | ""fixed"" | ""percent"" | ""wave"" | ""reps"" | ""sets"" | ""duration"" | ""distance"" | ""manual""
  - ""notes"": string|null

Верни ТОЛЬКО валидный JSON в блоке ```json ... ``` без лишнего текста, сохранив или обновив следующую программу:

```json
{programJson}
```";
    }

    public static (ProgramDocument? Program, List<string> Errors) ParseAndValidate(string rawInput)
    {
        List<string> errors = new();
        if (string.IsNullOrWhiteSpace(rawInput))
        {
            errors.Add("Вставьте JSON программы от ИИ.");
            return (null, errors);
        }

        string json = ExtractJson(rawInput);
        ProgramDocument? parsed;
        try
        {
            parsed = JsonSerializer.Deserialize<ProgramDocument>(json, JsonOptions);
        }
        catch (JsonException ex)
        {
            errors.Add($"Ошибка разбора JSON: {ex.Message}");
            return (null, errors);
        }

        if (parsed == null)
        {
            errors.Add("Пустой документ программы.");
            return (null, errors);
        }

        ProgramDocument normalized = NormalizeIds(parsed);
        ValidateProgram(normalized, errors);

        return errors.Count == 0 ? (normalized, errors) : (null, errors);
    }

    private static string ExtractJson(string raw)
    {
        foreach (Match match in Regex.Matches(raw, @"```(?:json)?\s*([\s\S]*?)\s*```", RegexOptions.IgnoreCase))
        {
            string candidate = match.Groups[1].Value.Trim();
            if (candidate.StartsWith('{')) { return candidate; }
        }

        int firstBrace = raw.IndexOf('{');
        int lastBrace = raw.LastIndexOf('}');
        if (firstBrace >= 0 && lastBrace > firstBrace)
        {
            return raw[firstBrace..(lastBrace + 1)].Trim();
        }
        return raw.Trim();
    }

    private static ProgramDocument NormalizeIds(ProgramDocument program)
    {
        Guid programId = program.Id == Guid.Empty ? Guid.NewGuid() : program.Id;
        List<WorkoutPlan> days = (program.Workouts ?? new()).Select(day => day with
        {
            Id = day.Id == Guid.Empty ? Guid.NewGuid() : day.Id,
            Exercises = (day.Exercises ?? new()).Select(ex => ex with
            {
                Id = ex.Id == Guid.Empty ? Guid.NewGuid() : ex.Id,
                CanonicalKey = string.IsNullOrWhiteSpace(ex.CanonicalKey) ? ex.Name.Trim().ToLowerInvariant() : ex.CanonicalKey.Trim().ToLowerInvariant(),
                ProgressionMode = string.IsNullOrWhiteSpace(ex.ProgressionMode) ? "double" : ex.ProgressionMode.Trim().ToLowerInvariant(),
                Step = ex.Step <= 0 ? 2.5m : ex.Step,
                LoadUnit = string.IsNullOrWhiteSpace(ex.LoadUnit) ? "kg" : ex.LoadUnit
            }).ToList()
        }).ToList();

        int cycleLen = program.CycleLength <= 0 ? Math.Max(1, days.Count) : Math.Clamp(program.CycleLength, 1, Math.Max(1, days.Count));
        return program with
        {
            Id = programId,
            Version = Math.Max(1, program.Version),
            CycleLength = cycleLen,
            CurrentCycleNumber = Math.Max(1, program.CurrentCycleNumber),
            Workouts = days,
            CreatedAt = program.CreatedAt ?? DateTimeOffset.UtcNow
        };
    }

    private static void ValidateProgram(ProgramDocument program, List<string> errors)
    {
        if (string.IsNullOrWhiteSpace(program.Name)) { errors.Add("Не указано название программы."); }
        if (program.Workouts.Count == 0) { errors.Add("В программе должен быть хотя бы один тренировочный день."); }

        HashSet<string> validModes = new() { "double", "fixed", "percent", "manual", "reps", "sets", "duration", "distance", "wave" };

        foreach (WorkoutPlan day in program.Workouts)
        {
            if (string.IsNullOrWhiteSpace(day.Name)) { errors.Add("У одного из дней не указано название."); }
            foreach (ExercisePlan ex in day.Exercises)
            {
                if (string.IsNullOrWhiteSpace(ex.Name)) { errors.Add($"В дне «{day.Name}» есть упражнение без названия."); }
                if (ex.Sets <= 0) { errors.Add($"«{ex.Name}»: количество подходов должно быть > 0."); }
                if (ex.MinReps <= 0 || ex.MaxReps < ex.MinReps) { errors.Add($"«{ex.Name}»: проверьте диапазон повторений ({ex.MinReps}–{ex.MaxReps})."); }
                if (ex.Weight < 0) { errors.Add($"«{ex.Name}»: вес не может быть отрицательным."); }
                if (ex.RestSeconds < 0) { errors.Add($"«{ex.Name}»: отдых не может быть отрицательным."); }
                if (!validModes.Contains(ex.ProgressionMode)) { errors.Add($"«{ex.Name}»: неизвестный режим прогрессии «{ex.ProgressionMode}»."); }
                if (ex.ProgressionMode == "percent" && ex.ProgressionPercent <= 0) { errors.Add($"«{ex.Name}»: процент прогрессии должен быть > 0."); }
                if (ex.ProgressionMode == "sets" && ex.MaxSets < ex.Sets) { errors.Add($"«{ex.Name}»: MaxSets меньше текущего числа подходов."); }
                if (ex.ProgressionMode == "duration" && (ex.TargetDurationSeconds is not > 0 || ex.DurationStep <= 0)) { errors.Add($"«{ex.Name}»: укажите целевую длительность и шаг."); }
                if (ex.ProgressionMode == "distance" && (ex.TargetDistance is not > 0 || ex.DistanceStep <= 0)) { errors.Add($"«{ex.Name}»: укажите целевую дистанцию и шаг."); }
                if (ex.ProgressionMode == "wave" && (ex.WaveBaseWeight is not > 0 || ex.WavePercentages == null || ex.WavePercentages.Count == 0 || ex.WavePercentages.Any(v => v <= 0)))
                {
                    errors.Add($"«{ex.Name}»: проверьте базовый вес и проценты волны.");
                }
            }
        }
    }
}
