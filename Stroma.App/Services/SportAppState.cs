using System.Text;
using System.Text.Json;
using Stroma.Core;

namespace Stroma.App.Services;

public sealed class SportAppState
{
    private readonly ISportRepository _repo;
    private readonly IRestTimerService _timer;
    private readonly IPlatformBridge _platform;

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
    public ProgramDocument? Program { get; private set; }
    public WorkoutDocument? ActiveWorkout { get; private set; }
    public WorkoutDocument? LastCompleted { get; private set; }
    public List<WorkoutDocument> History { get; private set; } = new();
    public List<MeasurementInput> Measurements { get; private set; } = new();
    public List<CardioInput> Cardio { get; private set; } = new();
    public List<NutritionInput> Nutrition { get; private set; } = new();
    public List<ExerciseInfo> CustomExercises { get; private set; } = new();

    public int CurrentDay => Program == null || Program.Workouts.Count == 0
        ? 0
        : Math.Clamp(Profile.Day ?? 0, 0, Program.Workouts.Count - 1);

    public int CurrentCycleNumber => Math.Max(1, Program?.CurrentCycleNumber ?? Profile.CycleNumber);

    public int? ReturnDayAfterAdHoc { get; private set; }

    public string EffectiveTheme => Profile.Theme switch
    {
        "light" => "light",
        "dark" => "dark",
        _ => _platform.GetSystemTheme()
    };

    public event Action? StateChanged;
    public void Notify() => StateChanged?.Invoke();

    public async Task InitializeAsync()
    {
        if (IsInitialized) { return; }
        await _repo.InitializeAsync();
        await ReloadAllAsync();
        if (!Profile.OnboardingCompleted && Program == null)
        {
            Section = "Онбординг";
        }
        IsInitialized = true;
        Notify();
    }

    public async Task ReloadAllAsync()
    {
        Profile = await _repo.GetProfileAsync();
        Program = await _repo.GetActiveProgramAsync();
        ActiveWorkout = await _repo.GetActiveWorkoutAsync();
        History = (await _repo.GetWorkoutHistoryAsync()).ToList();
        Measurements = (await _repo.GetMeasurementsAsync()).ToList();
        Cardio = (await _repo.GetCardioAsync()).ToList();
        Nutrition = (await _repo.GetNutritionAsync()).ToList();
        CustomExercises = (await _repo.GetCustomExercisesAsync()).ToList();
    }

    public async Task SaveProfileAsync(ProfileInput updated)
    {
        ProfileInput saved = updated with { Version = updated.Version + 1 };
        await _repo.SaveProfileAsync(saved);
        Profile = saved;
        Notify();
    }

    public async Task SetThemeAsync(string theme)
    {
        await SaveProfileAsync(Profile with { Theme = theme });
    }

    public async Task CreateStarterProgramAsync()
    {
        ProgramDocument starter = StarterProgram.Create();
        await _repo.SaveProgramAsync(starter, setActive: true);
        Program = starter;
        await SaveProfileAsync(Profile with
        {
            Day = 0,
            CycleLength = starter.CycleLength,
            CycleNumber = 1,
            OnboardingCompleted = true
        });
        Section = "Сегодня";
        Notify();
    }

    public async Task SaveProgramAsync(ProgramDocument program)
    {
        await _repo.SaveProgramAsync(program, setActive: true);
        Program = program;
        if ((Profile.Day ?? 0) >= program.Workouts.Count)
        {
            await SaveProfileAsync(Profile with { Day = 0, CycleLength = program.CycleLength });
        }
        Notify();
    }

    public async Task StartWorkoutDayAsync(int dayIndex, bool isCycleDay = true)
    {
        if (Program == null || dayIndex < 0 || dayIndex >= Program.Workouts.Count) { return; }

        ReturnDayAfterAdHoc = isCycleDay ? null : CurrentDay;
        WorkoutPlan rawPlan = Program.Workouts[dayIndex];
        WorkoutPlan cycleResolved = CycleEngine.ResolveForCycle(rawPlan, CurrentCycleNumber);
        WorkoutPlan adapted = Adaptation.Apply(cycleResolved, Profile.AdaptationWeek);

        WorkoutDocument workout = new(
            Guid.NewGuid(),
            Program.Id,
            Program.Version,
            adapted,
            DateTimeOffset.UtcNow,
            null,
            new(),
            1,
            CycleNumber: CurrentCycleNumber);

        await _repo.SaveWorkoutAsync(workout);
        ActiveWorkout = workout;
        Section = "Тренировка";
        Notify();
    }

    public async Task StartAdHocWorkoutAsync(string name, List<ExercisePlan> exercises)
    {
        ReturnDayAfterAdHoc = CurrentDay;
        WorkoutPlan plan = new(Guid.NewGuid(), string.IsNullOrWhiteSpace(name) ? "Внеплановая тренировка" : name.Trim(), exercises);
        WorkoutDocument workout = new(
            Guid.NewGuid(),
            Program?.Id ?? Guid.Empty,
            Program?.Version ?? 1,
            plan,
            DateTimeOffset.UtcNow,
            null,
            new(),
            1,
            CycleNumber: CurrentCycleNumber);
        await _repo.SaveWorkoutAsync(workout);
        ActiveWorkout = workout;
        Section = "Тренировка";
        Notify();
    }

    public async Task SaveSetAsync(SetInput set)
    {
        if (ActiveWorkout == null) { return; }
        string? canonicalKey = ActiveWorkout.Plan.Exercises.FirstOrDefault(e => e.Id == set.ExerciseId)?.CanonicalKey;
        SetInput stamped = set with { RecordedAt = set.RecordedAt ?? DateTimeOffset.UtcNow, Version = set.Version + 1 };
        await _repo.UpsertSetAsync(ActiveWorkout.Id, stamped, canonicalKey, ActiveWorkout.Sets.Count);
        ActiveWorkout = await _repo.GetWorkoutByIdAsync(ActiveWorkout.Id);
        Notify();
    }

    public async Task UpdateSetInWorkoutAsync(Guid workoutId, SetInput set)
    {
        WorkoutDocument? target = ActiveWorkout?.Id == workoutId ? ActiveWorkout : History.FirstOrDefault(w => w.Id == workoutId);
        if (target == null) { return; }
        string? key = target.Plan.Exercises.FirstOrDefault(e => e.Id == set.ExerciseId)?.CanonicalKey;
        await _repo.UpsertSetAsync(workoutId, set with { Version = set.Version + 1 }, key);
        await ReloadAllAsync();
        Notify();
    }

    public async Task DeleteSetAsync(Guid workoutId, Guid setId)
    {
        await _repo.DeleteSetAsync(workoutId, setId);
        if (ActiveWorkout?.Id == workoutId)
        {
            ActiveWorkout = await _repo.GetWorkoutByIdAsync(workoutId);
        }
        else
        {
            await ReloadAllAsync();
        }
        Notify();
    }

    public async Task SkipOrReplaceExerciseAsync(Guid exerciseId, bool skip, string? replacementName = null)
    {
        if (ActiveWorkout == null) { return; }
        List<Guid> skipped = (ActiveWorkout.SkippedExerciseIds ?? new()).ToList();
        Dictionary<Guid, string> replaced = ActiveWorkout.ReplacedExercises != null
            ? new(ActiveWorkout.ReplacedExercises)
            : new();
        WorkoutPlan plan = ActiveWorkout.Plan;

        if (skip && !skipped.Contains(exerciseId))
        {
            skipped.Add(exerciseId);
        }
        else if (!string.IsNullOrWhiteSpace(replacementName))
        {
            replaced[exerciseId] = replacementName.Trim();
            plan = plan with
            {
                Exercises = plan.Exercises.Select(e => e.Id == exerciseId ? e with { Name = replacementName.Trim() } : e).ToList()
            };
        }

        WorkoutDocument updated = ActiveWorkout with
        {
            Plan = plan,
            SkippedExerciseIds = skipped,
            ReplacedExercises = replaced,
            Version = ActiveWorkout.Version + 1
        };
        await _repo.SaveWorkoutAsync(updated);
        ActiveWorkout = updated;
        Notify();
    }

    public async Task SaveWorkoutNotesAsync(Guid workoutId, string? notes)
    {
        WorkoutDocument? w = await _repo.GetWorkoutByIdAsync(workoutId);
        if (w == null) { return; }
        WorkoutDocument updated = w with { Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim(), Version = w.Version + 1 };
        await _repo.SaveWorkoutAsync(updated);
        if (LastCompleted?.Id == workoutId) { LastCompleted = updated; }
        History = (await _repo.GetWorkoutHistoryAsync()).ToList();
        Notify();
    }

    public async Task CompleteActiveWorkoutAsync(string? notes = null)
    {
        if (ActiveWorkout == null) { return; }
        _timer.Skip();

        WorkoutDocument completed = ActiveWorkout with
        {
            CompletedAt = DateTimeOffset.UtcNow,
            Notes = string.IsNullOrWhiteSpace(notes) ? ActiveWorkout.Notes : notes.Trim(),
            Version = ActiveWorkout.Version + 1
        };
        await _repo.SaveWorkoutAsync(completed);

        LastCompleted = completed;
        ActiveWorkout = null;
        History = (await _repo.GetWorkoutHistoryAsync()).ToList();

        if (ReturnDayAfterAdHoc.HasValue)
        {
            int ret = ReturnDayAfterAdHoc.Value;
            ReturnDayAfterAdHoc = null;
            await SaveProfileAsync(Profile with { Day = ret });
        }
        else if (Program != null && Program.Workouts.Count > 0)
        {
            bool isCycleDay = CurrentDay < Program.CycleLength && completed.Plan.Id == Program.Workouts[CurrentDay].Id;
            (int nextDay, int nextCycle) = CycleEngine.AdvanceDayAndCycle(
                CurrentDay, Program.CycleLength, Program.Workouts.Count, CurrentCycleNumber, isCycleDay);

            if (nextCycle != Program.CurrentCycleNumber)
            {
                ProgramDocument nextProg = Program with { CurrentCycleNumber = nextCycle, Version = Program.Version + 1 };
                await _repo.SaveProgramAsync(nextProg, setActive: true);
                Program = nextProg;
            }
            await SaveProfileAsync(Profile with { Day = nextDay, CycleNumber = nextCycle });
        }

        Section = "Итоги";
        Notify();
    }

    public async Task ApplyRecommendationAsync(Guid exerciseId, Recommendation rec, decimal? overrideWeight = null)
    {
        if (Program == null) { return; }
        ProgramDocument updated = CycleEngine.ApplyRecommendationAcrossCycle(Program, exerciseId, rec, overrideWeight);
        if (updated.Version != Program.Version)
        {
            await _repo.SaveProgramAsync(updated, setActive: true);
            Program = updated;
            StatusMessage = "Нагрузка обновлена в программе (с учётом цикла).";
            Notify();
        }
    }

    public async Task SkipScheduledWorkoutAsync(bool advanceToNext)
    {
        if (advanceToNext && Program != null && Program.Workouts.Count > 0)
        {
            (int nextDay, int nextCycle) = CycleEngine.AdvanceDayAndCycle(
                CurrentDay, Program.CycleLength, Program.Workouts.Count, CurrentCycleNumber, true);
            if (nextCycle != Program.CurrentCycleNumber)
            {
                ProgramDocument nextProg = Program with { CurrentCycleNumber = nextCycle, Version = Program.Version + 1 };
                await _repo.SaveProgramAsync(nextProg, setActive: true);
                Program = nextProg;
            }
            await SaveProfileAsync(Profile with { Day = nextDay, CycleNumber = nextCycle });
        }
        Notify();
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

    public async Task<bool> ImportJsonBackupAsync(string json)
    {
        try
        {
            SportBackup? backup = JsonSerializer.Deserialize<SportBackup>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            if (backup == null) { return false; }
            await _repo.ImportBackupAsync(backup);
            await ReloadAllAsync();
            StatusMessage = "Резервная копия восстановлена.";
            Notify();
            return true;
        }
        catch
        {
            StatusMessage = "Не удалось прочитать файл резервной копии.";
            Notify();
            return false;
        }
    }

    public async Task DeleteAllDataAsync()
    {
        _timer.Skip();
        await _repo.DeleteAllDataAsync();
        Profile = new("", null, null, null, "Гипертрофия", TimeZoneInfo.Local.Id);
        Program = null;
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
