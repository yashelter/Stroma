using System.Text;
using System.Text.Json;
using Stroma.Core;

namespace Stroma.App.Services;

public sealed class SportAppState
{
    private readonly ISportRepository _repo;
    private readonly IRestTimerService _timer;
    private readonly IPlatformBridge _platform;
    private readonly SemaphoreSlim _workoutGate = new(1, 1);

    public SportAppState(ISportRepository repo, IRestTimerService timer, IPlatformBridge platform)
    {
        _repo = repo;
        _timer = timer;
        _platform = platform;
        _timer.Completed += () => StateChanged?.Invoke();
    }

    public bool IsInitialized { get; private set; }
    public string Section { get; set; } = "Сегодня";
    public string StatusMessage { get; set; } = "";

    public ProfileInput Profile { get; private set; } = new("", null, null, null, "Гипертрофия", TimeZoneInfo.Local.Id);
    public TrainingLibrary Training { get; private set; } = TrainingLibrary.Empty;
    public WorkoutDocument? ActiveWorkout { get; private set; }
    public WorkoutDocument? LastCompleted { get; private set; }
    public List<WorkoutDocument> History { get; private set; } = new();
    public List<MeasurementInput> Measurements { get; private set; } = new();
    public List<CardioInput> Cardio { get; private set; } = new();
    public List<NutritionInput> Nutrition { get; private set; } = new();
    public List<ExerciseInfo> CustomExercises { get; private set; } = new();

    public string EffectiveTheme => Profile.Theme switch
    {
        "light" => "light",
        "dark" => "dark",
        _ => _platform.GetSystemTheme()
    };

    public event Action? StateChanged;
    public void Notify() => StateChanged?.Invoke();

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        if (IsInitialized) { return; }
        await _repo.InitializeAsync(ct);
        await ReloadAllAsync(ct);
        if (!Profile.OnboardingCompleted && Training.Exercises.Count == 0)
        {
            Section = "Онбординг";
        }
        IsInitialized = true;
        Notify();
    }

    public async Task ReloadAllAsync(CancellationToken ct = default)
    {
        Profile = await _repo.GetProfileAsync(ct);
        Training = await _repo.GetTrainingLibraryAsync(ct);
        ActiveWorkout = await _repo.GetActiveWorkoutAsync(ct);
        History = (await _repo.GetWorkoutHistoryAsync(ct)).ToList();
        if (LastCompleted != null)
        {
            LastCompleted = History.Find(w => w.Id == LastCompleted.Id);
        }
        Measurements = (await _repo.GetMeasurementsAsync(ct)).ToList();
        Cardio = (await _repo.GetCardioAsync(ct)).ToList();
        Nutrition = (await _repo.GetNutritionAsync(ct)).ToList();
        CustomExercises = (await _repo.GetCustomExercisesAsync(ct)).ToList();
    }

    public async Task SaveProfileAsync(ProfileInput updated, CancellationToken ct = default)
    {
        ProfileInput saved = updated with { Version = updated.Version + 1 };
        await _repo.SaveProfileAsync(saved, ct);
        Profile = saved;
        Notify();
    }

    public async Task SetThemeAsync(string theme)
    {
        await SaveProfileAsync(Profile with { Theme = theme });
    }

    public async Task CreateStarterProgramAsync(CancellationToken ct = default)
    {
        TrainingLibrary starter = TrainingMigration.FromProgram(StarterProgram.Create(), Profile.Units);
        List<PoolExercise> exercises = Training.Exercises.Concat(
            starter.Exercises.Where(e => Training.Exercises.All(existing => existing.Key != e.Key))).ToList();
        List<WorkoutTemplate> workouts = Training.Workouts.Concat(
            starter.Workouts.Where(w => Training.Workouts.All(existing => existing.Name != w.Name))).ToList();
        if (await SaveTrainingAsync(Training with { Exercises = exercises, Workouts = workouts }, ct))
        {
            await SaveProfileAsync(Profile with { OnboardingCompleted = true }, ct);
            Section = "Сегодня";
            Notify();
        }
    }

    public async Task<bool> SaveTrainingAsync(TrainingLibrary next, CancellationToken ct = default)
    {
        bool saved = await _repo.TrySaveTrainingLibraryAsync(next, ct);
        Training = await _repo.GetTrainingLibraryAsync(ct);
        StatusMessage = saved ? "" : "Данные изменились. Проверьте текущие значения и повторите.";
        Notify();
        return saved;
    }

    public async Task<string?> StartWorkoutAsync(
        string name, IReadOnlyList<string> keys, WorkoutTemplate? template = null, CancellationToken ct = default)
    {
        await _workoutGate.WaitAsync(ct);
        try
        {
            if (ActiveWorkout != null)
            {
                return "Сначала завершите начатую тренировку.";
            }
            if (keys.Count == 0 || keys.Distinct().Count() != keys.Count)
            {
                return "Выберите хотя бы одно упражнение, без повторов.";
            }

            Training = await _repo.GetTrainingLibraryAsync(ct);
            List<ExercisePlan> exercises = new();
            foreach (string key in keys)
            {
                PoolExercise? exercise = Training.Exercises.Find(e => e.Key == key);
                if (exercise == null)
                {
                    return "Упражнение больше недоступно в пуле.";
                }
                if (NeedsStartingWeight(exercise))
                {
                    return $"Укажите стартовый вес упражнения «{exercise.Name}» в разделе «Упражнения».";
                }
                exercises.Add(TrainingProgression.Resolve(exercise, Training.ProgressFor(key)));
            }
            bool adapting = Profile.AdaptationWeek is >= 1 and <= 4;
            MesocycleState? meso = adapting ? null : Training.Mesocycle;
            WorkoutPlan rawPlan = new(
                template?.Id ?? Guid.NewGuid(),
                string.IsNullOrWhiteSpace(name) ? "Своя тренировка" : name.Trim(),
                exercises,
                template?.Notes);
            WorkoutPlan plan = adapting
                ? Adaptation.Apply(rawPlan, Profile.AdaptationWeek)
                : MesocycleEngine.Apply(rawPlan, meso);
            WorkoutDocument workout = new(
                Guid.NewGuid(),
                Guid.Empty,
                0,
                plan,
                DateTimeOffset.UtcNow,
                null,
                new(),
                1,
                IsDeload: meso?.IsDeloadWeek == true,
                MesocycleNumber: meso?.Number,
                MesocycleWeek: meso?.CurrentWeek,
                TargetRir: meso == null ? null : MesocycleEngine.TargetRir(meso));
            await _repo.SaveWorkoutAsync(workout, ct);
            ActiveWorkout = workout;
            Section = "Тренировка";
            Notify();
            return null;
        }
        finally
        {
            _workoutGate.Release();
        }
    }

    public static bool NeedsStartingWeight(PoolExercise exercise) =>
        exercise.Mode is TrainingProgression.CYCLE or TrainingProgression.DOUBLE &&
        exercise.StartWeight <= 0 &&
        exercise.LoadUnit != "bodyweight";

    public async Task<bool> StartMesocycleAsync(int workingWeeks = 5, CancellationToken ct = default)
    {
        int weeks = Math.Clamp(workingWeeks, 2, 12);
        int nextNumber = Training.Mesocycle == null ? 1 : Training.Mesocycle.Number + 1;
        MesocycleState next = new(Number: nextNumber, WorkingWeeks: weeks, CurrentWeek: 1, IsDeloadWeek: false, WeekStartedAt: DateTimeOffset.UtcNow);
        return await SaveTrainingAsync(Training with { Mesocycle = next }, ct);
    }

    public async Task<bool> AdvanceMesocycleWeekAsync(CancellationToken ct = default)
    {
        if (Training.Mesocycle == null) { return false; }
        MesocycleState next = MesocycleEngine.AdvanceWeek(Training.Mesocycle, DateTimeOffset.UtcNow);
        return await SaveTrainingAsync(Training with { Mesocycle = next }, ct);
    }

    public async Task<bool> StartEarlyDeloadAsync(CancellationToken ct = default)
    {
        if (Training.Mesocycle == null) { return false; }
        MesocycleState next = MesocycleEngine.StartEarlyDeload(Training.Mesocycle, DateTimeOffset.UtcNow);
        return await SaveTrainingAsync(Training with { Mesocycle = next }, ct);
    }

    public async Task<bool> DisableMesocycleAsync(CancellationToken ct = default) =>
        await SaveTrainingAsync(Training with { Mesocycle = null }, ct);

    public async Task<bool> SaveSetAsync(SetInput set, CancellationToken ct = default)
    {
        await _workoutGate.WaitAsync(ct);
        try
        {
            WorkoutDocument? active = ActiveWorkout;
            ExercisePlan? plan = active?.Plan.Exercises.Find(e => e.Id == set.ExerciseId);
            if (active == null || plan == null || active.SkippedExerciseIds?.Contains(plan.Id) == true)
            {
                return false;
            }
            string canonicalKey = TrainingMigration.HistoryKey(active, plan, Training.LegacyKeys);
            SetInput stamped = set with { RecordedAt = set.RecordedAt ?? DateTimeOffset.UtcNow, Version = set.Version + 1 };
            await _repo.UpsertSetAsync(active.Id, stamped, canonicalKey, active.Sets.Count, ct);
            ActiveWorkout = await _repo.GetWorkoutByIdAsync(active.Id, ct);
            Notify();
            return true;
        }
        finally
        {
            _workoutGate.Release();
        }
    }

    public async Task UpdateSetInWorkoutAsync(Guid workoutId, SetInput set, CancellationToken ct = default)
    {
        await _workoutGate.WaitAsync(ct);
        try
        {
            WorkoutDocument? target = ActiveWorkout?.Id == workoutId ? ActiveWorkout : History.FirstOrDefault(w => w.Id == workoutId);
            if (target == null) { return; }
            ExercisePlan? plan = target.Plan.Exercises.Find(e => e.Id == set.ExerciseId);
            string? key = plan != null ? TrainingMigration.HistoryKey(target, plan, Training.LegacyKeys) : null;
            await _repo.UpsertSetAsync(workoutId, set with { Version = set.Version + 1 }, key, ct: ct);
            await ReloadAllAsync(ct);
            Notify();
        }
        finally
        {
            _workoutGate.Release();
        }
    }

    public async Task DeleteSetAsync(Guid workoutId, Guid setId, CancellationToken ct = default)
    {
        await _workoutGate.WaitAsync(ct);
        try
        {
            await _repo.DeleteSetAsync(workoutId, setId, ct);
            if (ActiveWorkout?.Id == workoutId)
            {
                ActiveWorkout = await _repo.GetWorkoutByIdAsync(workoutId, ct);
            }
            else
            {
                await ReloadAllAsync(ct);
            }
            Notify();
        }
        finally
        {
            _workoutGate.Release();
        }
    }

    public async Task<bool> SkipOrReplaceExerciseAsync(Guid exerciseId, string? replacementKey = null, CancellationToken ct = default)
    {
        await _workoutGate.WaitAsync(ct);
        try
        {
            WorkoutDocument? active = ActiveWorkout;
            ExercisePlan? target = active?.Plan.Exercises.Find(e => e.Id == exerciseId);
            if (active == null || target == null)
            {
                return false;
            }
            List<Guid> skipped = active.SkippedExerciseIds?.ToList() ?? new();
            WorkoutPlan plan = active.Plan;
            if (replacementKey == null)
            {
                if (skipped.Contains(exerciseId))
                {
                    return true;
                }
                skipped.Add(exerciseId);
            }
            else
            {
                PoolExercise? replacement = Training.Exercises.Find(e => e.Key == replacementKey);
                if (replacement == null || NeedsStartingWeight(replacement) || active.Sets.Any(s => s.ExerciseId == exerciseId) ||
                    plan.Exercises.Any(e => TrainingMigration.HistoryKey(active, e, Training.LegacyKeys) == replacementKey))
                {
                    return false;
                }
                ExercisePlan resolved = TrainingProgression.Resolve(replacement, Training.ProgressFor(replacementKey));
                ExercisePlan adapted = Profile.AdaptationWeek is >= 1 and <= 4
                    ? Adaptation.Apply(resolved, Profile.AdaptationWeek)
                    : MesocycleEngine.Apply(resolved, active.IsDeload ? (Training.Mesocycle ?? new MesocycleState(IsDeloadWeek: true)) : Training.Mesocycle);
                plan = active.Plan with { Exercises = active.Plan.Exercises.Select(e => e.Id == exerciseId ? adapted : e).ToList() };
                skipped.Remove(exerciseId);
            }
            WorkoutDocument updated = active with { Plan = plan, SkippedExerciseIds = skipped, Version = active.Version + 1 };
            await _repo.SaveWorkoutAsync(updated, ct);
            ActiveWorkout = updated;
            Notify();
            return true;
        }
        finally
        {
            _workoutGate.Release();
        }
    }

    public async Task SaveWorkoutNotesAsync(Guid workoutId, string? notes, CancellationToken ct = default)
    {
        await _workoutGate.WaitAsync(ct);
        try
        {
            WorkoutDocument? w = await _repo.GetWorkoutByIdAsync(workoutId, ct);
            if (w == null) { return; }
            WorkoutDocument updated = w with { Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim(), Version = w.Version + 1 };
            await _repo.SaveWorkoutAsync(updated, ct);
            if (LastCompleted?.Id == workoutId) { LastCompleted = updated; }
            History = (await _repo.GetWorkoutHistoryAsync(ct)).ToList();
            Notify();
        }
        finally
        {
            _workoutGate.Release();
        }
    }

    public void OpenWorkoutSummary(WorkoutDocument workout)
    {
        LastCompleted = workout;
        Section = "Итоги";
        Notify();
    }

    public async Task CompleteActiveWorkoutAsync(string? notes = null, CancellationToken ct = default)
    {
        await _workoutGate.WaitAsync(ct);
        try
        {
            if (ActiveWorkout == null) { return; }
            _timer.Skip();

            WorkoutDocument completed = ActiveWorkout with
            {
                CompletedAt = DateTimeOffset.UtcNow,
                Notes = string.IsNullOrWhiteSpace(notes) ? ActiveWorkout.Notes : notes.Trim(),
                Version = ActiveWorkout.Version + 1
            };
            await _repo.SaveWorkoutAsync(completed, ct);

            LastCompleted = completed;
            ActiveWorkout = null;
            History = (await _repo.GetWorkoutHistoryAsync(ct)).ToList();

            Section = "Итоги";
            Notify();
        }
        finally
        {
            _workoutGate.Release();
        }
    }

    public (Recommendation Recommendation, ExerciseProgress? Next) Recommend(WorkoutDocument workout, ExercisePlan plan)
    {
        string key = TrainingMigration.HistoryKey(workout, plan, Training.LegacyKeys);
        PoolExercise? exercise = Training.Exercises.Find(e => e.Key == key);
        if (exercise == null || !plan.ProgressRevision.HasValue)
        {
            return (new Recommendation(plan.Weight, "Для этой записи сохранена прежняя цель.", Reps: plan.MinReps,
                DurationSeconds: plan.TargetDurationSeconds, Distance: plan.TargetDistance), null);
        }
        return TrainingProgression.Recommend(exercise, Training.ProgressFor(key), workout, plan, History, Training.LegacyKeys);
    }

    public async Task<bool> ApplyRecommendationAsync(
        Guid workoutId, Guid exerciseId, ExerciseProgress expected, CancellationToken ct = default)
    {
        await _workoutGate.WaitAsync(ct);
        try
        {
            if (ActiveWorkout != null)
            {
                return false;
            }
            Training = await _repo.GetTrainingLibraryAsync(ct);
            History = (await _repo.GetWorkoutHistoryAsync(ct)).ToList();
            WorkoutDocument? workout = History.Find(w => w.Id == workoutId && w.CompletedAt != null);
            ExercisePlan? plan = workout?.Plan.Exercises.Find(e => e.Id == exerciseId);
            if (workout == null || plan == null || Recommend(workout, plan).Next != expected)
            {
                return false;
            }
            string key = TrainingMigration.HistoryKey(workout, plan, Training.LegacyKeys);
            Dictionary<string, ExerciseProgress> progress = new(Training.Progress) { [key] = expected };
            return await SaveTrainingAsync(Training with { Progress = progress }, ct);
        }
        finally
        {
            _workoutGate.Release();
        }
    }

    public async Task AddMeasurementAsync(MeasurementInput item)
    {
        await _repo.AddMeasurementAsync(item);
        Measurements = (await _repo.GetMeasurementsAsync()).ToList();
        Notify();
    }

    public async Task AddCardioAsync(CardioInput item)
    {
        await _repo.AddCardioAsync(item);
        Cardio = (await _repo.GetCardioAsync()).ToList();
        Notify();
    }

    public async Task AddNutritionAsync(NutritionInput item)
    {
        await _repo.AddNutritionAsync(item);
        Nutrition = (await _repo.GetNutritionAsync()).ToList();
        Notify();
    }

    public async Task SaveCustomExerciseAsync(ExerciseInfo info)
    {
        await _repo.SaveCustomExerciseAsync(info);
        CustomExercises = (await _repo.GetCustomExercisesAsync()).ToList();
        Notify();
    }

    public async Task DeleteCustomExerciseAsync(string name)
    {
        await _repo.DeleteCustomExerciseAsync(name);
        CustomExercises = (await _repo.GetCustomExercisesAsync()).ToList();
        Notify();
    }

    public async Task ShareXlsxExportAsync()
    {
        SportBackup backup = await _repo.ExportBackupAsync();
        byte[] bytes = XlsxExporter.Export(backup);
        string fileName = $"sport-export-{DateTime.Now:yyyyMMdd-HHmm}.xlsx";
        await _platform.ShareBytesAsync(fileName, bytes, "Экспорт SPORT для ChatGPT (.xlsx)");
    }

    public async Task ShareJsonBackupAsync()
    {
        SportBackup backup = await _repo.ExportBackupAsync();
        string json = JsonSerializer.Serialize(backup, new JsonSerializerOptions { WriteIndented = true });
        string fileName = $"sport-backup-{DateTime.Now:yyyyMMdd-HHmm}.json";
        await _platform.ShareBytesAsync(fileName, Encoding.UTF8.GetBytes(json), "Полный бэкап SPORT (.json)");
    }

    public async Task<bool> ImportJsonBackupAsync(string json, CancellationToken ct = default)
    {
        try
        {
            SportBackup? backup = JsonSerializer.Deserialize<SportBackup>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            if (backup == null) { return false; }
            await _repo.ImportBackupAsync(backup, ct);
            await ReloadAllAsync(ct);
            StatusMessage = "Резервная копия восстановлена.";
            Notify();
            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            StatusMessage = "Не удалось восстановить резервную копию.";
            Notify();
            return false;
        }
    }

    public async Task DeleteAllDataAsync(CancellationToken ct = default)
    {
        _timer.Skip();
        await _repo.DeleteAllDataAsync(ct);
        Profile = new("", null, null, null, "Гипертрофия", TimeZoneInfo.Local.Id);
        Training = await _repo.GetTrainingLibraryAsync(ct);
        ActiveWorkout = null;
        LastCompleted = null;
        History.Clear();
        Measurements.Clear();
        Cardio.Clear();
        Nutrition.Clear();
        CustomExercises.Clear();
        Section = "Онбординг";
        Notify();
    }
}
