using Stroma.Core;

namespace Stroma.App.Services;

public static class TrainingTargetText
{
    public static string ExerciseName(PoolExercise exercise, TrainingLibrary library) =>
        library.Exercises.Any(item => item.Key != exercise.Key && string.Equals(item.Name, exercise.Name, StringComparison.OrdinalIgnoreCase))
            ? $"{exercise.Name} · {exercise.Key}" : exercise.Name;

    public static string Plan(ExercisePlan plan) => plan.ProgressionMode switch
    {
        TrainingProgression.DURATION => $"{plan.Sets} × {plan.TargetDurationSeconds} с",
        TrainingProgression.DISTANCE => $"{plan.Sets} × {plan.TargetDistance:0.##} м",
        _ => $"{plan.Sets} × {Reps(plan)} · {Weight(plan.Weight, plan.LoadUnit)}"
    };

    public static string Reps(ExercisePlan plan) => plan.MinReps == plan.MaxReps
        ? $"{plan.MinReps} повт." : $"{plan.MinReps}–{plan.MaxReps} повт.";

    public static string Weight(decimal value, string unit) => unit switch
    {
        "time" or "bodyweight" when value == 0 => "с весом тела",
        _ => $"{value:0.##} {Unit(unit)}"
    };

    public static string Unit(string unit) => unit == "lb" ? "фунт." : "кг";
}
