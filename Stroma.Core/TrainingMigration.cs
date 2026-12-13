using Stroma.Core.Legacy;

namespace Stroma.Core;

public static class TrainingMigration
{
    public static TrainingLibrary FromProgram(ProgramDocument? program, string massUnit = "kg")
    {
        Dictionary<string, PoolExercise> exercises = new();
        Dictionary<string, List<string>> groups = new();
        Dictionary<Guid, string> primaryKeys = new();
        Dictionary<string, string> alternateKeys = new();
        Dictionary<(string Key, string Name), string> alternates = new();
        List<WorkoutTemplate> workouts = new();
        if (program == null)
        {
            return TrainingLibrary.Empty;
        }

        HashSet<string> reserved = program.Workouts.SelectMany(w => w.Exercises).Select(LegacyKey).ToHashSet();
        foreach (WorkoutPlan workout in program.Workouts)
        {
            List<string> keys = new();
            foreach (ExercisePlan exercise in workout.Exercises)
            {
                string baseKey = LegacyKey(exercise);
                PoolExercise item = Convert(exercise, baseKey, massUnit);
                if (!groups.TryGetValue(baseKey, out List<string>? variants))
                {
                    variants = new();
                    groups.Add(baseKey, variants);
                }
                string? key = variants.Find(candidate => SameLegacyLoad(exercises[candidate], item with { Key = candidate }));
                if (key == null)
                {
                    key = variants.Count == 0 ? baseKey : AllocateKey($"{baseKey}:{exercise.Id:N}", reserved);
                    variants.Add(key);
                    exercises.Add(key, item with { Key = key });
                }
                else if (exercises[key].StartWeight == 0 && item.StartWeight > 0)
                {
                    exercises[key] = item with { Key = key };
                }
                keys.Add(key);
                primaryKeys[exercise.Id] = key;
                if (!string.IsNullOrWhiteSpace(exercise.AlternateWithName))
                {
                    string alternate = exercise.AlternateWithName.Trim();
                    string normalizedName = alternate.ToLowerInvariant();
                    if (!alternates.TryGetValue((key, normalizedName), out string? alternateKey))
                    {
                        alternateKey = AllocateKey(AlternateKey(key, alternate), reserved);
                        alternates.Add((key, normalizedName), alternateKey);
                        exercises.Add(alternateKey, item with { Key = alternateKey, Name = alternate, StartWeight = 0 });
                    }
                    alternateKeys[AlternateSlot(exercise.Id, alternate)] = alternateKey;
                }
            }
            if (keys.Count > 0)
            {
                workouts.Add(new WorkoutTemplate(workout.Id, workout.Name, keys.Distinct().ToList(), workout.Notes));
            }
        }
        return new TrainingLibrary(exercises.Values.ToList(), workouts, new(), LegacyKeys: new(primaryKeys, alternateKeys));
    }

    internal static TrainingLibrary RemoveRetiredStarter(TrainingLibrary library)
    {
        const string KEY_PREFIX = "swimming:";
        const string TEMPLATE_NAME = "Плавание";
        const string EXERCISE_NAME = "Плавание · 30–45 минут";
        const int DURATION_SECONDS = 1800;
        const int DURATION_STEP = 300;
        const int REST_SECONDS = 60;

        // Earlier releases generated a new GUID for each copy of this non-shared starter.
        HashSet<string> retired = library.Exercises.Where(e =>
            e.Key.StartsWith(KEY_PREFIX, StringComparison.Ordinal) && Guid.TryParseExact(e.Key.AsSpan(KEY_PREFIX.Length), "N", out _) &&
            e.Name == EXERCISE_NAME && e.Sets == 1 && e.StartWeight == 0 && e.Step == 1 &&
            e.Mode == TrainingProgression.DURATION && e.DurationSeconds == DURATION_SECONDS &&
            e.DurationStep == DURATION_STEP && e.RestSeconds == REST_SECONDS &&
            e.RepsByStage is null or [30] && e.Notes == null && e.Muscles == null).Select(e => e.Key).ToHashSet();
        if (retired.Count == 0)
        {
            return library;
        }

        List<WorkoutTemplate> workouts = library.Workouts.Where(w =>
            w.Name != TEMPLATE_NAME || w.Notes != null || w.ExerciseKeys.Count != 1 || !retired.Contains(w.ExerciseKeys[0])).ToList();
        retired.ExceptWith(workouts.SelectMany(w => w.ExerciseKeys));
        return library with
        {
            Workouts = workouts,
            Exercises = library.Exercises.Where(e => !retired.Contains(e.Key)).ToList(),
            Progress = library.Progress.Where(pair => !retired.Contains(pair.Key)).ToDictionary()
        };
    }

    public static string HistoryKey(WorkoutDocument workout, ExercisePlan exercise, LegacyExerciseKeys? legacyKeys = null)
    {
        if (exercise.ProgressRevision.HasValue)
        {
            return CycleEngine.NormalizeKey(exercise);
        }
        if (workout.ReplacedExercises?.TryGetValue(exercise.Id, out string? replacement) == true)
        {
            return replacement.Trim().ToLowerInvariant();
        }
        string key = legacyKeys?.Primary.GetValueOrDefault(exercise.Id) ?? LegacyKey(exercise);
        return string.Equals(exercise.Name, exercise.AlternateWithName, StringComparison.OrdinalIgnoreCase)
            ? legacyKeys?.Alternates.GetValueOrDefault(AlternateSlot(exercise.Id, exercise.Name)) ?? AlternateKey(key, exercise.Name)
            : key;
    }

    private static string LegacyKey(ExercisePlan exercise)
    {
        string key = CycleEngine.NormalizeKey(exercise);
        return exercise.UseSharedWeight ? key : $"{key}:{exercise.Id:N}";
    }

    private static string AlternateKey(string key, string name) => $"{key}:{name.Trim().ToLowerInvariant()}";

    private static string AlternateSlot(Guid id, string name) => $"{id:N}:{name.Trim().ToLowerInvariant()}";

    private static string AllocateKey(string preferred, HashSet<string> reserved)
    {
        string key = preferred;
        int suffix = 2;
        while (!reserved.Add(key))
        {
            key = $"{preferred}:{suffix++}";
        }
        return key;
    }

    private static bool SameLegacyLoad(PoolExercise left, PoolExercise right) =>
        (left.StartWeight == 0 || right.StartWeight == 0 || left.StartWeight == right.StartWeight) &&
        TrainingImport.SameSettings(left with { StartWeight = right.StartWeight }, right);

    private static PoolExercise Convert(ExercisePlan exercise, string key, string massUnit)
    {
        string mode = exercise.ProgressionMode switch
        {
            TrainingProgression.DOUBLE or TrainingProgression.DURATION or TrainingProgression.DISTANCE => exercise.ProgressionMode,
            TrainingProgression.MANUAL or "reps" or "sets" => TrainingProgression.MANUAL,
            _ when exercise.LoadUnit == "bodyweight" => TrainingProgression.MANUAL,
            _ => TrainingProgression.CYCLE
        };
        int min = Math.Max(1, exercise.MinReps);
        List<int>? reps = null;
        if (mode == TrainingProgression.CYCLE)
        {
            const int REPS_DECREMENT = 2;
            reps = new List<int>();
            for (int target = exercise.MaxReps; target > min; target -= REPS_DECREMENT)
            {
                reps.Add(target);
            }
            reps.Add(min);
        }
        else if (mode == TrainingProgression.MANUAL)
        {
            reps = [min];
        }
        string unit = exercise.LoadUnit is "time" or "bodyweight" ? exercise.LoadUnit : massUnit;
        return new PoolExercise(key, exercise.Name, exercise.Sets, exercise.Weight, exercise.Step,
            reps, exercise.RestSeconds, unit,
            mode, exercise.TargetDurationSeconds, exercise.DurationStep, exercise.TargetDistance,
            exercise.DistanceStep, exercise.PerDumbbell, exercise.Notes,
            mode == TrainingProgression.DOUBLE ? min : null,
            mode == TrainingProgression.DOUBLE ? Math.Max(min, exercise.MaxReps) : null);
    }
}
