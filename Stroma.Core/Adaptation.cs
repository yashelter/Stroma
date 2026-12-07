namespace Stroma.Core;

public static class Adaptation
{
    public static WorkoutPlan Apply(WorkoutPlan plan, int? week)
    {
        if (week is < 1 or > 4 || week == null) { return plan; }
        return plan with { Exercises = plan.Exercises.Select(exercise => Apply(exercise, week)).ToList() };
    }

    public static ExercisePlan Apply(ExercisePlan exercise, int? week)
    {
        if (week is < 1 or > 4 || week == null)
        {
            return exercise;
        }
        int? maxSets = week == 1 ? 1 : week is 2 or 3 ? 2 : null;
        return exercise with { Sets = maxSets.HasValue ? Math.Min(exercise.Sets, maxSets.Value) : exercise.Sets, IncreaseAllowed = false };
    }
    public static bool CanAdvance(int week, DateTimeOffset? startedAt, DateTimeOffset now, int completedStrengthSessions, bool recovered)
    {
        if (week is < 1 or > 4 || !startedAt.HasValue || startedAt.Value > now || !recovered) { return false; }
        int requiredSessions = week == 1 ? 2 : 3;
        return now - startedAt.Value >= TimeSpan.FromDays(7) && completedStrengthSessions >= requiredSessions;
    }
}
