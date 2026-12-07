namespace Stroma.Core;

public sealed record PoolExercise(
    string Key,
    string Name,
    int Sets,
    decimal StartWeight = 0,
    decimal Step = 2.5m,
    List<int>? RepsByStage = null,
    int RestSeconds = 120,
    string LoadUnit = "kg",
    string Mode = TrainingProgression.CYCLE,
    int? DurationSeconds = null,
    int DurationStep = 5,
    decimal? Distance = null,
    decimal DistanceStep = 100,
    bool PerDumbbell = false,
    string? Notes = null);

public sealed record WorkoutTemplate(Guid Id, string Name, List<string> ExerciseKeys, string? Notes = null);

public sealed record ExerciseProgress(
    int Revision = 0,
    int Cycle = 1,
    int Stage = 0,
    decimal? CycleStart = null,
    int? DurationSeconds = null,
    decimal? Distance = null);

public sealed record LegacyExerciseKeys(Dictionary<Guid, string> Primary, Dictionary<string, string> Alternates);

public sealed record TrainingLibrary(
    List<PoolExercise> Exercises,
    List<WorkoutTemplate> Workouts,
    Dictionary<string, ExerciseProgress> Progress,
    int Version = 0,
    LegacyExerciseKeys? LegacyKeys = null)
{
    public static TrainingLibrary Empty => new(new(), new(), new());

    public ExerciseProgress ProgressFor(string key) => Progress.GetValueOrDefault(key) ?? new ExerciseProgress();
}
