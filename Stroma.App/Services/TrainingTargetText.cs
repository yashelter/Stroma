using Stroma.Core;

namespace Stroma.App.Services;

public static class TrainingTargetText
{
    public static string RecommendationText(Recommendation rec, ExercisePlan plan, string unit)
    {
        if (rec.DurationSeconds.HasValue)
        {
            return $"{rec.DurationSeconds} с";
        }
        if (rec.Distance.HasValue)
        {
            return $"{rec.Distance} м";
        }
        if (plan.ProgressionMode == TrainingProgression.DOUBLE && rec.Weight == plan.Weight && plan.MinReps != plan.MaxReps)
        {
            return $"{Weight(rec.Weight, unit)} × {plan.MinReps}–{plan.MaxReps}";
        }
        return $"{Weight(rec.Weight, unit)} × {rec.Reps ?? plan.MinReps}";
    }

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

    public static string Set(SetInput set, string? mode, string unit) => mode switch
    {
        TrainingProgression.DURATION => $"{set.DurationSeconds} с",
        TrainingProgression.DISTANCE => $"{set.Distance} м",
        _ => $"{Weight(set.Weight, unit)} × {set.Reps}"
    };

    public static string Unit(string unit) => unit switch
    {
        "lb" => "фунт.",
        "time" => "с",
        "bodyweight" => "доп. кг",
        _ => "кг"
    };
}
