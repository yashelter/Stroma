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
    string? Notes = null,
    int? MinReps = null,
    int? MaxReps = null,
    string? Muscles = null,
    List<int>? SetsByStage = null,
    List<TimedInterval>? Intervals = null)
{
    internal IEnumerable<int> CycleSets() => SetsByStage ?? Enumerable.Repeat(Sets, RepsByStage?.Count ?? 0);
}

public sealed record WorkoutTemplate(Guid Id, string Name, List<string> ExerciseKeys, string? Notes = null);

public sealed record ExerciseProgress(
    int Revision = 0,
    int Cycle = 1,
    int Stage = 0,
    decimal? CycleStart = null,
    int? DurationSeconds = null,
    decimal? Distance = null,
    decimal? WorkingWeight = null,
    List<decimal>? CycleWeights = null);

public sealed record MesocycleState(
    int Number = 1,
    int WorkingWeeks = 5,
    int CurrentWeek = 1,
    bool IsDeloadWeek = false,
    decimal DeloadWeightFactor = 0.82m,
    decimal DeloadSetFactor = 0.5m,
    List<string>? TargetRirByWeek = null,
    DateTimeOffset? WeekStartedAt = null);

public sealed record LegacyExerciseKeys(Dictionary<Guid, string> Primary, Dictionary<string, string> Alternates);

public sealed record TrainingLibrary(
    List<PoolExercise> Exercises,
    List<WorkoutTemplate> Workouts,
    Dictionary<string, ExerciseProgress> Progress,
    int Version = 0,
    LegacyExerciseKeys? LegacyKeys = null,
    MesocycleState? Mesocycle = null)
{
    public static TrainingLibrary Empty => new(new(), new(), new());

    public ExerciseProgress ProgressFor(string key) => Progress.GetValueOrDefault(key) ?? new ExerciseProgress();
}
