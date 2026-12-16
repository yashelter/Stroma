using Stroma.Core;

namespace Stroma.App.Components.Program;

internal static class ExerciseGroup
{
    internal const string ALL = "Все";
    internal const string UPPER = "Верх";
    internal const string LOWER = "Низ";

    private static readonly string[] LowerMuscles = ["ног", "бедр", "ягодиц", "квадрицеп", "икр", "голен"];
    private static readonly string[] UpperMuscles = ["груд", "спин", "плеч", "дельт", "трицеп", "бицеп", "предплеч", "широчайш"];

    internal static string Muscles(PoolExercise exercise, IEnumerable<ExerciseInfo> custom) =>
        exercise.Muscles ?? ExerciseCatalog.Find(exercise.Name, custom, exercise.Key).Muscles;

    internal static string Group(string muscles)
    {
        string normalized = muscles.ToLowerInvariant();
        return LowerMuscles.Any(normalized.Contains) ? LOWER : UpperMuscles.Any(normalized.Contains) ? UPPER : ALL;
    }
}
