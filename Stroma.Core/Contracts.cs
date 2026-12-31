namespace Stroma.Core;

public sealed record ExercisePlan(
    Guid Id,
    string Name,
    int Sets,
    int MinReps,
    int MaxReps,
    decimal Weight,
    decimal Step,
    int RestSeconds,
    bool IncreaseAllowed = true,
    string ProgressionMode = "double",
    decimal ProgressionPercent = 2.5m,
    int MaxSets = 5,
    int? TargetDurationSeconds = null,
    decimal? TargetDistance = null,
    int DurationStep = 5,
    decimal DistanceStep = 100,
    decimal? WaveBaseWeight = null,
    List<decimal>? WavePercentages = null,
    int WaveIndex = 0,
    string? CanonicalKey = null,
    bool UseSharedWeight = true,
    bool PerDumbbell = false,
    string? SupersetGroup = null,
    string? Notes = null,
    string? AlternateWithName = null,
    decimal? ReferenceWeight = null,
    decimal? StartingCoefficient = null,
    string LoadUnit = "kg",
    int? ProgressRevision = null,
    int? ExerciseCycle = null,
    int? ExerciseStage = null,
    string? Muscles = null,
    bool SessionOnly = false,
    List<TimedInterval>? Intervals = null
);

public sealed record SessionTarget(decimal Weight, int Sets, int Reps);

public sealed record WorkoutPlan(Guid Id, string Name, List<ExercisePlan> Exercises, string? Notes = null, int EstimatedMinutes = 55);

public sealed record ProgramDocument(
    Guid Id,
    string Name,
    int Version,
    List<WorkoutPlan> Workouts,
    int CycleLength = 3,
    int CurrentCycleNumber = 1,
    int? MaxExercisesPerWorkout = 5,
    DateTimeOffset? CreatedAt = null
);

public sealed record SetInput(
    Guid Id,
    Guid ExerciseId,
    decimal Weight,
    int Reps,
    bool Warmup,
    bool Pain,
    bool TechniqueIssue,
    int Version = 0,
    int? DurationSeconds = null,
    decimal? Distance = null,
    DateTimeOffset? RecordedAt = null,
    int? Rir = null,
    List<int>? IntervalSeconds = null
);

public sealed record WorkoutDocument(
    Guid Id,
    Guid ProgramId,
    int ProgramVersion,
    WorkoutPlan Plan,
    DateTimeOffset StartedAt,
    DateTimeOffset? CompletedAt,
    List<SetInput> Sets,
    int Version,
    int CycleNumber = 1,
    string? Notes = null,
    List<Guid>? SkippedExerciseIds = null,
    Dictionary<Guid, string>? ReplacedExercises = null,
    int? PostCardioMinutes = null,
    bool IsDeload = false,
    int? MesocycleNumber = null,
    int? MesocycleWeek = null,
    string? TargetRir = null,
    List<Guid>? AcceptedExerciseIds = null,
    Dictionary<Guid, Recommendation>? AcceptedRecommendations = null
);

public sealed record Recommendation(
    decimal Weight,
    string Reason,
    bool RequiresReview = false,
    int? Reps = null,
    int? Sets = null,
    int? DurationSeconds = null,
    decimal? Distance = null,
    int? WaveIndex = null,
    bool IsStagnating = false,
    bool AppliedAutomatically = false,
    CycleStepEdit? StepEdit = null
);

public sealed record ProfileInput(
    string Name,
    int? Age,
    decimal? Height,
    decimal? Weight,
    string Goal,
    string TimeZone,
    int? CycleLength = null,
    int? Day = null,
    DateTime? NextWorkoutDate = null,
    int? AdaptationWeek = null,
    int Version = 0,
    DateTimeOffset? AdaptationWeekStartedAt = null,
    decimal? Waist = null,
    string? Experience = null,
    string? BreakDuration = null,
    int? WorkoutsPerWeek = null,
    int? PreferredDurationMinutes = null,
    string? Equipment = null,
    string? Limitations = null,
    string Units = "kg",
    int? TargetCalories = null,
    int? TargetProtein = null,
    bool NutritionEnabled = true,
    bool OnboardingCompleted = false,
    string Theme = "system",
    string VisibleTodayMetrics = "weight,workouts,calories,protein",
    int CycleNumber = 1,
    bool BodyMassInKg = false,
    bool AutoApplyRecommendations = true
);

public sealed record MeasurementInput(
    Guid Id,
    DateTimeOffset At,
    decimal? Weight,
    decimal? Waist,
    decimal? Chest = null,
    decimal? Shoulders = null,
    decimal? Arms = null,
    decimal? Thigh = null,
    Dictionary<string, decimal>? CustomMetrics = null
);

public sealed record CardioInput(
    Guid Id,
    DateTimeOffset At,
    string Type,
    int Minutes,
    decimal? Distance,
    string? Comment,
    string? Style = null,
    int? Intervals = null,
    int? PerceivedIntensity = null
);

public sealed record NutritionInput(
    Guid Id,
    DateTimeOffset At,
    int? Calories,
    decimal? Protein,
    decimal? Fat,
    decimal? Carbohydrates,
    decimal? SleepHours,
    string? Wellbeing,
    int? Fatigue
);

public sealed record ChartPoint(DateTimeOffset At, decimal Value);

public sealed record ExerciseInfo(
    string Name,
    string Muscles,
    string Equipment,
    string Category,
    string? SecondaryMuscles = null,
    string? Technique = null,
    string? CommonMistakes = null,
    string? Alternatives = null,
    bool IsCustom = false,
    bool IsFavorite = false
);

public sealed record MuscleVolumeStat(string MuscleGroup, int DirectSets, int IndirectSets);

public sealed record WeeklyMuscleVolumeStat(
    string MuscleGroup,
    int TotalDirectSets,
    int TotalIndirectSets,
    decimal DirectSetsPerWeek,
    decimal IndirectSetsPerWeek);

public sealed record CalorieRecommendation(bool HasEnoughData, int? SuggestedCalories, string Reason);

public sealed record SportBackup(
    int SchemaVersion,
    DateTimeOffset ExportedAt,
    ProfileInput? Profile,
    List<ProgramDocument> Programs,
    List<WorkoutDocument> Workouts,
    List<MeasurementInput> Measurements,
    List<CardioInput> Cardio,
    List<NutritionInput> Nutrition,
    List<ExerciseInfo> CustomExercises,
    TrainingLibrary? Training = null
);
