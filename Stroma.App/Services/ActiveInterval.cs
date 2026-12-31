using System.Text.Json;
using Stroma.Core;

namespace Stroma.App.Services;

internal sealed record ActiveInterval(Guid Workout, int Version, Guid Exercise, IntervalClock.Snapshot Clock,
    bool Warmup, bool Pain, bool TechniqueIssue)
{
    private const string KEY = "active_timed_set";

    public static void Save(WorkoutDocument workout, ExercisePlan plan, SetDraft draft)
    {
        ActiveInterval value = new(workout.Id, workout.Version, plan.Id, draft.Clock!.Capture(),
            draft.Warmup, draft.Pain, draft.TechniqueIssue);
        Preferences.Default.Set(KEY, JsonSerializer.Serialize(value));
    }

    public static void Clear() => Preferences.Default.Remove(KEY);

    public static void Restore(SportAppState state)
    {
        string json = Preferences.Default.Get(KEY, "");
        if (json.Length == 0 || state.ActiveWorkout is not { } workout)
        {
            return;
        }
        ActiveInterval? saved = JsonSerializer.Deserialize<ActiveInterval>(json);
        if (saved == null || saved.Workout != workout.Id || saved.Version != workout.Version)
        {
            Clear();
            return;
        }
        int index = workout.Plan.Exercises.FindIndex(e => e.Id == saved.Exercise);
        if (index < 0)
        {
            Clear();
            return;
        }
        ExercisePlan exercise = workout.Plan.Exercises[index];
        state.ActiveExerciseIndex = index;
        SetDraft draft = state.DraftFor(exercise);
        draft.Clock ??= IntervalClock.Restore(TimedInterval.For(exercise), saved.Clock);
        draft.Warmup = saved.Warmup;
        draft.Pain = saved.Pain;
        draft.TechniqueIssue = saved.TechniqueIssue;
    }
}
