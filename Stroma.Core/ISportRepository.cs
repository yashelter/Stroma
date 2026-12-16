namespace Stroma.Core;

public interface ISportRepository
{
    Task InitializeAsync(CancellationToken ct = default);

    Task<ProfileInput> GetProfileAsync(CancellationToken ct = default);
    Task SaveProfileAsync(ProfileInput profile, CancellationToken ct = default);
    Task SaveInitialProfileAsync(ProfileInput profile, MeasurementInput measurement, CancellationToken ct = default);

    Task<IReadOnlyList<ProgramDocument>> GetProgramsAsync(CancellationToken ct = default);
    Task<ProgramDocument?> GetActiveProgramAsync(CancellationToken ct = default);
    Task SaveProgramAsync(ProgramDocument program, bool setActive = true, CancellationToken ct = default);
    Task<TrainingLibrary> GetTrainingLibraryAsync(CancellationToken ct = default);
    Task<bool> TrySaveTrainingLibraryAsync(TrainingLibrary library, CancellationToken ct = default);
    Task<bool> TrySaveCompletedWorkoutAsync(WorkoutDocument workout, TrainingLibrary? updatedTraining, CancellationToken ct = default);

    Task<WorkoutDocument?> GetActiveWorkoutAsync(CancellationToken ct = default);
    Task<WorkoutDocument?> GetWorkoutByIdAsync(Guid id, CancellationToken ct = default);
    Task<IReadOnlyList<WorkoutDocument>> GetWorkoutHistoryAsync(CancellationToken ct = default);
    Task SaveWorkoutAsync(WorkoutDocument workout, CancellationToken ct = default);
    Task DeleteWorkoutAsync(Guid workoutId, CancellationToken ct = default);
    Task DiscardActiveWorkoutAsync(CancellationToken ct = default);
    Task UpsertSetAsync(Guid workoutId, SetInput set, string? canonicalKey = null, int orderIndex = 0, CancellationToken ct = default);
    Task DeleteSetAsync(Guid workoutId, Guid setId, CancellationToken ct = default);

    Task<IReadOnlyList<MeasurementInput>> GetMeasurementsAsync(CancellationToken ct = default);
    Task AddMeasurementAsync(MeasurementInput item, CancellationToken ct = default);
    Task DeleteMeasurementAsync(Guid id, CancellationToken ct = default);

    Task<IReadOnlyList<CardioInput>> GetCardioAsync(CancellationToken ct = default);
    Task AddCardioAsync(CardioInput item, CancellationToken ct = default);
    Task DeleteCardioAsync(Guid id, CancellationToken ct = default);

    Task<IReadOnlyList<NutritionInput>> GetNutritionAsync(CancellationToken ct = default);
    Task AddNutritionAsync(NutritionInput item, CancellationToken ct = default);
    Task DeleteNutritionAsync(Guid id, CancellationToken ct = default);

    Task<IReadOnlyList<ExerciseInfo>> GetCustomExercisesAsync(CancellationToken ct = default);
    Task SaveCustomExerciseAsync(ExerciseInfo info, CancellationToken ct = default);
    Task DeleteCustomExerciseAsync(string name, CancellationToken ct = default);

    Task<SportBackup> ExportBackupAsync(CancellationToken ct = default);
    Task ImportBackupAsync(SportBackup backup, CancellationToken ct = default);
    Task DeleteAllDataAsync(CancellationToken ct = default);
}
