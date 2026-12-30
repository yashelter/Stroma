using System.Text;
using System.Text.Json;
using Stroma.Core;

namespace Stroma.App.Services;

public sealed class SportAppState : IDisposable
{
    private const string DEFAULT_WORKOUT_NAME = "Своя тренировка";
    private const int MIN_WORKING_WEEKS = 2;
    private const int MAX_WORKING_WEEKS = 12;
    private readonly ISportRepository _repo;
    private readonly IRestTimerService _timer;
    private readonly IPlatformBridge _platform;
    private readonly SemaphoreSlim _workoutGate = new(1, 1);

    public SportAppState(ISportRepository repo, IRestTimerService timer, IPlatformBridge platform)
    {
        _repo = repo;
        _timer = timer;
        _platform = platform;
        _timer.Completed += Notify;
    }

    public void Dispose()
    {
        _timer.Completed -= Notify;
        _workoutGate.Dispose();
    }

    public bool IsInitialized { get; private set; }
    public string Section { get; set; } = "Сегодня";
    public string StatusMessage { get; set; } = "";

    public ProfileInput Profile { get; private set; } = new("", null, null, null, "Гипертрофия", TimeZoneInfo.Local.Id);
    public TrainingLibrary Training { get; private set; } = TrainingLibrary.Empty;
    public WorkoutDocument? ActiveWorkout { get; private set; }
    public WorkoutDocument? LastCompleted { get; private set; }
    public int ActiveExerciseIndex { get; set; }
    public bool ShowAllExercises { get; set; }
    public List<string> TodayDraftKeys { get; set; } = new();
    public string TodayDraftName { get; set; } = DEFAULT_WORKOUT_NAME;
    public Guid? TodayDraftTemplateId { get; set; }
    public Dictionary<string, SessionTarget> TodayTargets { get; set; } = new();

    public void SelectTodayTemplate(WorkoutTemplate? template)
    {
        TodayTargets.Clear();
        TodayDraftTemplateId = template?.Id;
        TodayDraftKeys = template?.ExerciseKeys.ToList() ?? new List<string>();
        TodayDraftName = template?.Name ?? DEFAULT_WORKOUT_NAME;
        Section = "Сегодня";
        Notify();
    }

    private readonly Dictionary<Guid, SetDraft> _drafts = new();

    public SetDraft DraftFor(ExercisePlan exercise)
    {
        if (!_drafts.TryGetValue(exercise.Id, out SetDraft? draft))
        {
            SetInput? previous = ActiveWorkout?.Sets.LastOrDefault(s => s.ExerciseId == exercise.Id && !s.Warmup);
            draft = new SetDraft(exercise, previous);
            _drafts.Add(exercise.Id, draft);
        }
        return draft;
    }

    public static int RemainingSets(WorkoutDocument workout) =>
        workout.Plan.Exercises.Where(e => workout.SkippedExerciseIds?.Contains(e.Id) != true)
            .Sum(e => Math.Max(0, e.Sets - workout.Sets.Count(s => !s.Warmup && s.ExerciseId == e.Id)));

    public int NextExerciseIndex()
    {
        if (ActiveWorkout is not WorkoutDocument workout)
        {
            return ActiveExerciseIndex;
        }
        List<ExercisePlan> exercises = workout.Plan.Exercises;
        for (int offset = 0; offset < exercises.Count; offset++)
        {
            int index = (ActiveExerciseIndex + offset) % exercises.Count;
            ExercisePlan item = exercises[index];
            if (workout.SkippedExerciseIds?.Contains(item.Id) != true &&
                workout.Sets.Count(s => s.ExerciseId == item.Id && !s.Warmup) < item.Sets)
            {
                return index;
            }
        }
        return ActiveExerciseIndex;
    }

    private void RefreshUnchangedDraft(WorkoutDocument workout, Guid exerciseId)
    {
        if (!_drafts.TryGetValue(exerciseId, out SetDraft? draft) ||
            workout.Plan.Exercises.Find(e => e.Id == exerciseId) is not ExercisePlan plan)
        {
            return;
        }

        SetDraft initial = new(plan, workout.Sets.LastOrDefault(s => s.ExerciseId == exerciseId && !s.Warmup));
        if (draft.Weight == initial.Weight && draft.Reps == initial.Reps &&
            draft.Distance == initial.Distance && draft.DurationSeconds == initial.DurationSeconds &&
            !draft.Warmup && !draft.Pain && !draft.TechniqueIssue)
        {
            _drafts.Remove(exerciseId);
        }
    }

    private void ResetWorkoutView()
    {
        _drafts.Clear();
        ActiveExerciseIndex = 0;
        ShowAllExercises = false;
        TodayDraftKeys = new List<string>();
        TodayDraftName = DEFAULT_WORKOUT_NAME;
        TodayDraftTemplateId = null;
        TodayTargets.Clear();
    }

    public List<WorkoutDocument> History { get; private set; } = new();
    public List<MeasurementInput> Measurements { get; private set; } = new();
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
        Nutrition = (await _repo.GetNutritionAsync(ct)).ToList();
        CustomExercises = (await _repo.GetCustomExercisesAsync(ct)).ToList();
    }

    public async Task SaveProfileAsync(ProfileInput updated, CancellationToken ct = default)
    {
        await _workoutGate.WaitAsync(ct);
        try
        {
            ProfileInput saved = updated with { Version = Profile.Version + 1, BodyMassInKg = true };
            bool firstMeasurement = !Profile.OnboardingCompleted && saved.OnboardingCompleted &&
                Measurements.Count == 0 && (saved.Weight.HasValue || saved.Waist.HasValue);
            if (firstMeasurement)
            {
                MeasurementInput measurement = new(Guid.NewGuid(), DateTimeOffset.UtcNow, saved.Weight, saved.Waist);
                await _repo.SaveInitialProfileAsync(saved, measurement, ct);
                Measurements.Add(measurement);
            }
            else
            {
                await _repo.SaveProfileAsync(saved, ct);
            }
            Profile = saved;
            Notify();
        }
        finally
        {
            _workoutGate.Release();
        }
    }

    public async Task SetThemeAsync(string theme, CancellationToken ct = default)
    {
        await SaveProfileAsync(Profile with { Theme = theme }, ct);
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
        await _workoutGate.WaitAsync(ct);
        try
        {
            bool saved = await _repo.TrySaveTrainingLibraryAsync(next, ct);
            Training = await _repo.GetTrainingLibraryAsync(ct);
            StatusMessage = saved ? "" : "Данные изменились. Проверьте текущие значения и повторите.";
            Notify();
            return saved;
        }
        finally
        {
            _workoutGate.Release();
        }
    }

    public async Task<bool> DeleteExerciseAsync(string key, bool removeFromTemplates, CancellationToken ct = default)
    {
        if (!Training.Exercises.Any(e => e.Key == key) ||
            !removeFromTemplates && Training.Workouts.Any(w => w.ExerciseKeys.Contains(key)))
        {
            return false;
        }
        Dictionary<string, ExerciseProgress> progress = new(Training.Progress);
        progress.Remove(key);
        TrainingLibrary next = Training with
        {
            Exercises = Training.Exercises.Where(e => e.Key != key).ToList(),
            Progress = progress,
            Workouts = Training.Workouts
                .Where(w => w.ExerciseKeys.Count != 1 || w.ExerciseKeys[0] != key)
                .Select(w => w with { ExerciseKeys = w.ExerciseKeys.Where(k => k != key).ToList() }).ToList()
        };
        if (!await SaveTrainingAsync(next, ct))
        {
            return false;
        }
        TodayDraftKeys.Remove(key);
        TodayTargets.Remove(key);
        if (!Training.Workouts.Any(w => w.Id == TodayDraftTemplateId))
        {
            TodayDraftTemplateId = null;
        }
        return true;
    }

    public ExercisePlan PreviewTarget(PoolExercise exercise)
    {
        ExercisePlan plan = TrainingProgression.Resolve(exercise, Training.ProgressFor(exercise.Key));
        return Profile.AdaptationWeek is >= 1 and <= 4
            ? Adaptation.Apply(plan, Profile.AdaptationWeek)
            : MesocycleEngine.Apply(plan, Training.Mesocycle);
    }

    public static ExercisePlan WithTarget(ExercisePlan plan, SessionTarget? target) =>
        target == null ? plan : plan with
        {
            Weight = target.Weight, Sets = target.Sets, MinReps = target.Reps, MaxReps = target.Reps,
            SessionOnly = true, IncreaseAllowed = false, ExerciseCycle = null, ExerciseStage = null
        };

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
                ExercisePlan target = PreviewTarget(exercise);
                SessionTarget? change = TodayTargets.GetValueOrDefault(key);
                if (change != null && (change.Weight < 0 || change.Sets < 1 || change.Reps < 1 ||
                    exercise.Mode is TrainingProgression.DISTANCE or TrainingProgression.DURATION))
                {
                    return $"Проверьте разовую цель для «{exercise.Name}».";
                }
                exercises.Add(WithTarget(target, change));
            }
            bool adapting = Profile.AdaptationWeek is >= 1 and <= 4;
            MesocycleState? meso = adapting ? null : Training.Mesocycle;
            WorkoutPlan plan = new(
                template?.Id ?? Guid.NewGuid(),
                string.IsNullOrWhiteSpace(name) ? DEFAULT_WORKOUT_NAME : name.Trim(),
                exercises,
                template?.Notes);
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
                MesocycleWeek: meso?.CurrentWeek);
            await _repo.SaveWorkoutAsync(workout, ct);
            ResetWorkoutView();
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

    public async Task<bool> StartMesocycleAsync(int workingWeeks = 5, decimal deloadSetFactor = 0.5m,
        decimal deloadWeightFactor = 0.82m, CancellationToken ct = default)
    {
        if (deloadSetFactor is <= 0 or > 1 || deloadWeightFactor is <= 0 or > 1)
        {
            return false;
        }
        int weeks = Math.Clamp(workingWeeks, MIN_WORKING_WEEKS, MAX_WORKING_WEEKS);
        int nextNumber = Training.Mesocycle == null ? 1 : Training.Mesocycle.Number + 1;
        MesocycleState next = new(Number: nextNumber, WorkingWeeks: weeks,
            DeloadSetFactor: deloadSetFactor, DeloadWeightFactor: deloadWeightFactor, WeekStartedAt: DateTimeOffset.UtcNow);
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
            _drafts.Remove(set.ExerciseId);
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
            if (target == null || !target.Sets.Any(s => s.Id == set.Id && s.ExerciseId == set.ExerciseId))
            {
                return;
            }
            ExercisePlan? plan = target.Plan.Exercises.Find(e => e.Id == set.ExerciseId);
            string? key = plan != null ? TrainingMigration.HistoryKey(target, plan, Training.LegacyKeys) : null;
            await _repo.UpsertSetAsync(workoutId, set with { Version = set.Version + 1 }, key, ct: ct);
            if (ActiveWorkout?.Id == workoutId)
            {
                ActiveWorkout = await _repo.GetWorkoutByIdAsync(workoutId, ct);
                RefreshUnchangedDraft(target, set.ExerciseId);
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

    public async Task DeleteSetAsync(Guid workoutId, Guid setId, CancellationToken ct = default)
    {
        await _workoutGate.WaitAsync(ct);
        try
        {
            await _repo.DeleteSetAsync(workoutId, setId, ct);
            if (ActiveWorkout?.Id == workoutId)
            {
                WorkoutDocument previous = ActiveWorkout;
                ActiveWorkout = await _repo.GetWorkoutByIdAsync(workoutId, ct);
                if (previous.Sets.Find(s => s.Id == setId) is SetInput removed)
                {
                    RefreshUnchangedDraft(previous, removed.ExerciseId);
                }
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
                if (!skipped.Remove(exerciseId))
                {
                    skipped.Add(exerciseId);
                }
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
                MesocycleState? deload = active.IsDeload
                    ? (Training.Mesocycle ?? new MesocycleState()) with { IsDeloadWeek = true }
                    : null;
                ExercisePlan adapted = !active.IsDeload && Profile.AdaptationWeek is >= 1 and <= 4
                    ? Adaptation.Apply(resolved, Profile.AdaptationWeek)
                    : MesocycleEngine.Apply(resolved, deload);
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
            TrainingLibrary? updatedTraining = null;
            if (Profile.AutoApplyRecommendations && !completed.IsDeload)
            {
                (completed, updatedTraining) = ApplyAutomaticRecommendations(completed);
            }
            if (!await _repo.TrySaveCompletedWorkoutAsync(completed, updatedTraining, ct))
            {
                await ReloadAllAsync(ct);
                if (ActiveWorkout == null)
                {
                    Section = "Сегодня";
                }
                Notify();
                throw new InvalidOperationException("Workout or training library changed during completion.");
            }
            if (updatedTraining != null)
            {
                Training = updatedTraining with { Version = updatedTraining.Version + 1 };
            }

            ResetWorkoutView();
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

    private (WorkoutDocument Workout, TrainingLibrary? Training) ApplyAutomaticRecommendations(WorkoutDocument completed)
    {
        Dictionary<string, ExerciseProgress> progress = new(Training.Progress);
        Dictionary<Guid, Recommendation> accepted = new();
        foreach (ExercisePlan plan in completed.Plan.Exercises)
        {
            (Recommendation recommendation, ExerciseProgress? next) = Recommend(completed, plan);
            if (next == null || recommendation.RequiresReview)
            {
                continue;
            }
            string key = TrainingMigration.HistoryKey(completed, plan, Training.LegacyKeys);
            progress[key] = next;
            accepted[plan.Id] = recommendation with { AppliedAutomatically = true };
        }
        if (accepted.Count == 0)
        {
            return (completed, null);
        }
        return (completed with
        {
            AcceptedExerciseIds = accepted.Keys.ToList(),
            AcceptedRecommendations = accepted
        }, Training with { Progress = progress });
    }

    public async Task DiscardActiveWorkoutAsync(CancellationToken ct = default)
    {
        await _workoutGate.WaitAsync(ct);
        try
        {
            if (ActiveWorkout == null)
            {
                return;
            }
            await _repo.DiscardActiveWorkoutAsync(ct);
            _timer.Skip();
            History.RemoveAll(w => w.Id == ActiveWorkout.Id);
            ActiveWorkout = null;
            ResetWorkoutView();
            Section = "Сегодня";
            Notify();
        }
        finally
        {
            _workoutGate.Release();
        }
    }

    public async Task DeleteWorkoutAsync(Guid workoutId, CancellationToken ct = default)
    {
        await _workoutGate.WaitAsync(ct);
        try
        {
            if (ActiveWorkout?.Id == workoutId)
            {
                return;
            }
            await _repo.DeleteWorkoutAsync(workoutId, ct);
            History.RemoveAll(w => w.Id == workoutId);
            if (LastCompleted?.Id == workoutId)
            {
                LastCompleted = null;
            }
            Notify();
        }
        finally
        {
            _workoutGate.Release();
        }
    }

    public (Recommendation Recommendation, ExerciseProgress? Next) Recommend(WorkoutDocument workout, ExercisePlan plan)
    {
        if (workout.AcceptedRecommendations?.GetValueOrDefault(plan.Id) is Recommendation accepted)
        {
            return (accepted, null);
        }
        if (workout.AcceptedExerciseIds?.Contains(plan.Id) == true)
        {
            return (new Recommendation(plan.Weight, "Принято"), null);
        }
        string key = TrainingMigration.HistoryKey(workout, plan, Training.LegacyKeys);
        PoolExercise? exercise = Training.Exercises.Find(e => e.Key == key);
        if (exercise == null || !plan.ProgressRevision.HasValue)
        {
            return (new Recommendation(plan.Weight, "Для этой записи сохранена прежняя цель.", Reps: plan.MinReps,
                DurationSeconds: plan.TargetDurationSeconds, Distance: plan.TargetDistance), null);
        }
        (Recommendation recommendation, ExerciseProgress? next) = TrainingProgression.Recommend(
            exercise, Training.ProgressFor(key), workout, plan, History, Training.LegacyKeys);
        return (recommendation with { Sets = recommendation.Sets ?? plan.Sets }, next);
    }

    public ExerciseProgress? CycleTarget(WorkoutDocument workout, ExercisePlan plan)
    {
        if (ActiveWorkout != null || workout.IsDeload || !plan.IncreaseAllowed || plan.SessionOnly ||
            plan.ProgressionMode != TrainingProgression.CYCLE || plan.CanonicalKey is not string key ||
            Training.Exercises.Find(e => e.Key == key) is not { Mode: TrainingProgression.CYCLE } exercise ||
            plan.ExerciseStage is not int stage || !plan.ProgressRevision.HasValue)
        {
            return null;
        }
        (Recommendation rec, ExerciseProgress? pending) = Recommend(workout, plan);
        bool applied = workout.AcceptedRecommendations?.ContainsKey(plan.Id) == true;
        ExerciseProgress? target = applied ? Training.ProgressFor(key) : pending;
        bool rollover = stage == exercise.RepsByStage!.Count;
        if (rec.RequiresReview || target == null || target.Stage != (rollover ? 0 : stage) ||
            target.Cycle != plan.ExerciseCycle + (rollover ? 1 : 0) || rollover && target.CycleStart == null ||
            target.Revision != (rec.StepEdit?.Revision ?? plan.ProgressRevision + 1) ||
            TrainingProgression.Resolve(exercise, target).Weight != rec.Weight ||
            History.Any(w => w.CompletedAt > workout.CompletedAt && w.Plan.Exercises.Any(p => p.CanonicalKey == key &&
                !p.SessionOnly && w.Sets.Any(set => set.ExerciseId == p.Id && !set.Warmup))))
        {
            return null;
        }
        return target;
    }

    public Task<bool> ApplyRecommendationAsync(
        Guid workoutId, Guid exerciseId, ExerciseProgress expected, CancellationToken ct = default) =>
        SaveRecommendationAsync(workoutId, exerciseId, expected, null, CycleStepScope.Once, ct);

    public Task<bool> ChangeCycleStepAsync(Guid workoutId, Guid exerciseId, ExerciseProgress expected,
        decimal step, CycleStepScope scope, CancellationToken ct = default) =>
        SaveRecommendationAsync(workoutId, exerciseId, expected, step, scope, ct);

    private async Task<bool> SaveRecommendationAsync(Guid workoutId, Guid exerciseId, ExerciseProgress expected,
        decimal? step, CycleStepScope scope, CancellationToken ct)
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
            if (workout == null || plan == null)
            {
                return false;
            }
            (Recommendation recommendation, ExerciseProgress? next) = Recommend(workout, plan);
            if (step.HasValue)
            {
                next = CycleTarget(workout, plan);
            }
            if (next == null || (next with { CycleWeights = expected.CycleWeights }) != expected ||
                !(next.CycleWeights ?? []).SequenceEqual(expected.CycleWeights ?? []))
            {
                return false;
            }
            string key = TrainingMigration.HistoryKey(workout, plan, Training.LegacyKeys);
            List<PoolExercise> exercises = Training.Exercises;
            if (step is decimal increment)
            {
                if (!CycleStepEdit.IsValid(increment, scope, next.Stage))
                {
                    return false;
                }
                PoolExercise exercise = exercises.Single(e => e.Key == key);
                next = next with { Revision = Training.ProgressFor(key).Revision + 1 };
                (PoolExercise updatedExercise, ExerciseProgress adjusted, CycleStepEdit edit) =
                    CycleStepEdit.Preview(exercise, next, increment, scope, recommendation.StepEdit);
                next = adjusted;
                exercises = exercises.Select(e => e.Key == key ? updatedExercise : e).ToList();
                recommendation = recommendation with
                {
                    Weight = TrainingProgression.Resolve(updatedExercise, adjusted).Weight,
                    Reason = "Шаг изменён вручную.",
                    AppliedAutomatically = false,
                    StepEdit = edit
                };
            }
            Dictionary<string, ExerciseProgress> progress = new(Training.Progress) { [key] = next };
            Dictionary<Guid, Recommendation> accepted = new(workout.AcceptedRecommendations ?? [])
            {
                [exerciseId] = recommendation
            };
            WorkoutDocument updated = workout with
            {
                AcceptedExerciseIds = (workout.AcceptedExerciseIds ?? []).Append(exerciseId).Distinct().ToList(),
                AcceptedRecommendations = accepted,
                Version = workout.Version + 1
            };
            if (!await _repo.TrySaveCompletedWorkoutAsync(updated, Training with { Progress = progress, Exercises = exercises }, ct))
            {
                return false;
            }
            Training = await _repo.GetTrainingLibraryAsync(ct);
            History[History.IndexOf(workout)] = updated;
            if (LastCompleted?.Id == workout.Id)
            {
                LastCompleted = updated;
            }
            Notify();
            return true;
        }
        finally
        {
            _workoutGate.Release();
        }
    }

    public async Task DeleteMeasurementAsync(Guid id, CancellationToken ct = default)
    {
        await _repo.DeleteMeasurementAsync(id, ct);
        Measurements.RemoveAll(item => item.Id == id);
        Notify();
    }

    public async Task DeleteNutritionAsync(Guid id, CancellationToken ct = default)
    {
        await _repo.DeleteNutritionAsync(id, ct);
        Nutrition.RemoveAll(item => item.Id == id);
        Notify();
    }

    public async Task AddMeasurementAsync(MeasurementInput item, CancellationToken ct = default)
    {
        await _repo.AddMeasurementAsync(item, ct);
        Measurements = (await _repo.GetMeasurementsAsync(ct)).ToList();
        Notify();
    }

    public async Task AddNutritionAsync(NutritionInput item, CancellationToken ct = default)
    {
        await _repo.AddNutritionAsync(item, ct);
        Nutrition = (await _repo.GetNutritionAsync(ct)).ToList();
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
        string fileName = $"stroma-export-{DateTime.Now:yyyyMMdd-HHmm}.xlsx";
        await _platform.ShareBytesAsync(fileName, bytes, "Экспорт Stroma для ChatGPT (.xlsx)");
    }

    public async Task ShareJsonBackupAsync()
    {
        SportBackup backup = await _repo.ExportBackupAsync();
        string json = JsonSerializer.Serialize(backup, new JsonSerializerOptions { WriteIndented = true });
        string fileName = $"stroma-backup-{DateTime.Now:yyyyMMdd-HHmm}.json";
        await _platform.ShareBytesAsync(fileName, Encoding.UTF8.GetBytes(json), "Полный бэкап Stroma (.json)");
    }

    public async Task<bool> ImportJsonBackupAsync(string json, CancellationToken ct = default)
    {
        await _workoutGate.WaitAsync(ct);
        try
        {
            SportBackup? backup = JsonSerializer.Deserialize<SportBackup>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            if (backup == null) { return false; }
            await _repo.ImportBackupAsync(backup, ct);
            _timer.Skip();
            LastCompleted = null;
            ResetWorkoutView();
            await ReloadAllAsync(ct);
            StatusMessage = "Резервная копия восстановлена.";
            Notify();
            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        // The backup boundary handles untrusted JSON and transactional SQLite failures.
        catch (Exception)
        {
            StatusMessage = "Не удалось восстановить резервную копию.";
            Notify();
            return false;
        }
        finally
        {
            _workoutGate.Release();
        }
    }

    public async Task DeleteAllDataAsync(CancellationToken ct = default)
    {
        await _workoutGate.WaitAsync(ct);
        try
        {
            await _repo.DeleteAllDataAsync(ct);
            _timer.Skip();
            LastCompleted = null;
            ResetWorkoutView();
            await ReloadAllAsync(ct);
            Section = "Онбординг";
            Notify();
        }
        finally
        {
            _workoutGate.Release();
        }
    }
}
