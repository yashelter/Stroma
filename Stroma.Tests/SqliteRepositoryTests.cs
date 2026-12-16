using Stroma.Core;

namespace Stroma.Tests;

public sealed class SqliteRepositoryTests : IDisposable
{
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"sport-test-{Guid.NewGuid():N}.db");

    [Fact]
    public async Task EditingDiaryEntriesPreservesIdentityAndDateAsync()
    {
        SqliteSportRepository repo = new(_dbPath);
        await repo.InitializeAsync();
        DateTimeOffset at = DateTimeOffset.UtcNow.AddDays(-1);
        MeasurementInput mass = new(Guid.NewGuid(), at, 75m, null);
        CardioInput run = new(Guid.NewGuid(), at, "Бег", 20, null, null);
        NutritionInput meal = new(Guid.NewGuid(), at, 500, null, null, null, null, null, null);
        await repo.AddMeasurementAsync(mass);
        await repo.AddCardioAsync(run);
        await repo.AddNutritionAsync(meal);

        await repo.AddMeasurementAsync(mass with { Waist = 85m });
        await repo.AddCardioAsync(run with { Minutes = 25 });
        await repo.AddNutritionAsync(meal with { Calories = 600 });

        Assert.Equal(mass with { Waist = 85m }, Assert.Single(await repo.GetMeasurementsAsync()));
        Assert.Equal(run with { Minutes = 25 }, Assert.Single(await repo.GetCardioAsync()));
        Assert.Equal(meal with { Calories = 600 }, Assert.Single(await repo.GetNutritionAsync()));
    }

    [Fact]
    public async Task RetiredStarterIsRemovedWithoutAffectingUserPlansHistoryOrLegacyRecordsAsync()
    {
        SqliteSportRepository repo = new(_dbPath);
        await repo.InitializeAsync();
        TrainingLibrary initial = await repo.GetTrainingLibraryAsync();
        PoolExercise starter = new($"swimming:{Guid.NewGuid():N}", "Плавание · 30–45 минут", 1, 0, 1, [30], 60,
            Mode: TrainingProgression.DURATION, DurationSeconds: 1800, DurationStep: 300);
        PoolExercise shared = starter with { Key = $"swimming:{Guid.NewGuid():N}", LoadUnit = "time", RepsByStage = null };
        PoolExercise custom = starter with { Key = "my_swim" };
        WorkoutTemplate userPlan = new(Guid.NewGuid(), "Плавание", [custom.Key]);
        WorkoutTemplate combined = new(Guid.NewGuid(), "Мой план", [shared.Key, custom.Key]);
        TrainingLibrary previous = initial with
        {
            Exercises = [starter, shared, custom],
            Workouts = [new(Guid.NewGuid(), "Плавание", [starter.Key]), userPlan, combined],
            Progress = new() { [starter.Key] = new(DurationSeconds: 2100) }
        };
        Assert.True(await repo.TrySaveTrainingLibraryAsync(previous));
        DateTimeOffset now = DateTimeOffset.UtcNow;
        CardioInput record = new(Guid.NewGuid(), now, "Плавание", 30, null, null);
        await repo.AddCardioAsync(record);
        ExercisePlan plan = TrainingProgression.Resolve(starter, new());
        WorkoutDocument completed = new(Guid.NewGuid(), Guid.Empty, 0, new(Guid.NewGuid(), "Плавание", [plan]),
            now.AddMinutes(-30), now, [], 1);
        await repo.SaveWorkoutAsync(completed);

        TrainingLibrary migrated = await repo.GetTrainingLibraryAsync();
        Assert.DoesNotContain(migrated.Exercises, e => e.Key == starter.Key);
        Assert.DoesNotContain(starter.Key, migrated.Progress.Keys);
        Assert.Equal([userPlan.Id, combined.Id], migrated.Workouts.Select(w => w.Id));
        Assert.Contains(migrated.Exercises, e => e.Key == shared.Key);
        Assert.Contains(migrated.Exercises, e => e.Key == custom.Key);
        await repo.ImportBackupAsync(await repo.ExportBackupAsync());
        Assert.Equal(record, Assert.Single(await repo.GetCardioAsync()));
        Assert.Equal(completed.Id, Assert.Single(await repo.GetWorkoutHistoryAsync()).Id);
    }

    [Fact]
    public async Task FullLifecycleWorksOfflineInSqlite()
    {
        SqliteSportRepository repo = new(_dbPath);
        await repo.InitializeAsync();

        ProfileInput profile = new("Alex", 30, 180m, 80m, "Гипертрофия", "UTC", OnboardingCompleted: true);
        await repo.SaveProfileAsync(profile);

        ProgramDocument prog = StarterProgram.Create();
        await repo.SaveProgramAsync(prog);

        WorkoutDocument workout = new(Guid.NewGuid(), prog.Id, prog.Version, prog.Workouts[0], DateTimeOffset.UtcNow, null, new(), 1);
        await repo.SaveWorkoutAsync(workout);

        Guid exId = prog.Workouts[0].Exercises[0].Id;
        SetInput set1 = new(Guid.NewGuid(), exId, 40m, 10, false, false, false);
        await repo.UpsertSetAsync(workout.Id, set1, "squat", 0);

        WorkoutDocument? loadedActive = await repo.GetActiveWorkoutAsync();
        Assert.NotNull(loadedActive);
        Assert.Single(loadedActive!.Sets);
        Assert.Equal(40m, loadedActive.Sets[0].Weight);

        await repo.SaveWorkoutAsync(loadedActive with { CompletedAt = DateTimeOffset.UtcNow });
        Assert.Null(await repo.GetActiveWorkoutAsync());

        SportBackup backup = await repo.ExportBackupAsync();
        await repo.DeleteAllDataAsync();
        Assert.Empty(await repo.GetWorkoutHistoryAsync());

        await repo.ImportBackupAsync(backup);
        IReadOnlyList<WorkoutDocument> restored = await repo.GetWorkoutHistoryAsync();
        Assert.Single(restored);
        Assert.Equal("Alex", (await repo.GetProfileAsync()).Name);
    }

    [Fact]
    public async Task LegacyProgramAndActiveWorkoutSurviveLibraryMigrationAndRestore()
    {
        SqliteSportRepository repo = new(_dbPath);
        await repo.InitializeAsync();
        await repo.SaveProfileAsync((await repo.GetProfileAsync()) with { Units = "lb" });
        ProgramDocument program = StarterProgram.Create();
        WorkoutPlan day = program.Workouts[0];
        ExercisePlan bench = day.Exercises.Find(e => e.CanonicalKey == "bench_press")!;
        day.Exercises[day.Exercises.IndexOf(bench)] = bench with { Weight = 60m };
        await repo.SaveProgramAsync(program);
        WorkoutDocument active = new(Guid.NewGuid(), program.Id, program.Version, day, DateTimeOffset.UtcNow, null,
            [new SetInput(Guid.NewGuid(), bench.Id, 60m, 12, false, false, false)], 1);
        await repo.SaveWorkoutAsync(active);

        TrainingLibrary initial = await repo.GetTrainingLibraryAsync();
        PoolExercise exercise = Assert.Single(initial.Exercises, e => e.Key == "bench_press");
        Assert.Equal(60m, exercise.StartWeight);
        Assert.Equal("lb", exercise.LoadUnit);
        Assert.Equal(TrainingProgression.DOUBLE, exercise.Mode);
        Assert.Equal(8, exercise.MinReps);
        Assert.Equal(12, exercise.MaxReps);
        Assert.Equal(program.Workouts.Count, initial.Workouts.Count);
        Assert.Contains(initial.Exercises, e => e.Name == "Разгибания на трицепс");
        WorkoutDocument migrated = Assert.IsType<WorkoutDocument>(await repo.GetActiveWorkoutAsync());
        Assert.Equal(active.Id, migrated.Id);
        Assert.Equal(60m, Assert.Single(migrated.Sets).Weight);
        Assert.Equal(exercise.Key, TrainingMigration.HistoryKey(migrated, migrated.Plan.Exercises.Find(e => e.Id == bench.Id)!));

        ExerciseProgress accepted = new(Revision: 1, WorkingWeight: 62.5m);
        TrainingLibrary updated = initial with { Progress = new() { [exercise.Key] = accepted } };
        Assert.True(await repo.TrySaveTrainingLibraryAsync(updated));
        Assert.False(await repo.TrySaveTrainingLibraryAsync(initial));
        SportBackup backup = await repo.ExportBackupAsync();
        await Assert.ThrowsAsync<NullReferenceException>(() => repo.ImportBackupAsync(backup with
        {
            CustomExercises = [new ExerciseInfo(null!, "", "", "")]
        }));
        Assert.Equal(accepted, (await repo.GetTrainingLibraryAsync()).ProgressFor(exercise.Key));
        Assert.Equal(active.Id, (await repo.GetActiveWorkoutAsync())?.Id);
        await repo.ImportBackupAsync(backup);
        Assert.Equal(accepted, (await repo.GetTrainingLibraryAsync()).ProgressFor(exercise.Key));
        Assert.Equal(active.Id, (await repo.GetActiveWorkoutAsync())?.Id);

        await repo.ImportBackupAsync(backup with { SchemaVersion = 1, Training = null });
        Assert.Equal(60m, (await repo.GetTrainingLibraryAsync()).Exercises.Find(e => e.Key == exercise.Key)?.StartWeight);
    }

    [Fact]
    public async Task InitializeMigratesMissingRirColumnAndValidatesDoubleBackup()
    {
        // Create an existing legacy SQLite DB without the 'rir' column in 'sets'
        await using (Microsoft.Data.Sqlite.SqliteConnection legacyConn = new($"Data Source={_dbPath}"))
        {
            await legacyConn.OpenAsync();
            await using Microsoft.Data.Sqlite.SqliteCommand create = legacyConn.CreateCommand();
            create.CommandText = @"
CREATE TABLE sets (
    id TEXT PRIMARY KEY,
    workout_id TEXT NOT NULL,
    exercise_id TEXT NOT NULL,
    canonical_key TEXT NULL,
    weight REAL NOT NULL,
    reps INTEGER NOT NULL,
    warmup INTEGER NOT NULL,
    pain INTEGER NOT NULL,
    technique_issue INTEGER NOT NULL,
    duration_seconds INTEGER NULL,
    distance REAL NULL,
    order_index INTEGER NOT NULL DEFAULT 0
);";
            await create.ExecuteNonQueryAsync();
        }

        SqliteSportRepository repo = new(_dbPath);
        await repo.InitializeAsync();

        // Verify 'rir' column was added via ALTER TABLE
        await using (Microsoft.Data.Sqlite.SqliteConnection checkConn = new($"Data Source={_dbPath}"))
        {
            await checkConn.OpenAsync();
            await using Microsoft.Data.Sqlite.SqliteCommand pragma = checkConn.CreateCommand();
            pragma.CommandText = "PRAGMA table_info(sets);";
            List<string> columns = new();
            await using Microsoft.Data.Sqlite.SqliteDataReader reader = await pragma.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                columns.Add(reader.GetString(1));
            }
            Assert.Contains("rir", columns);
        }

        // Verify saving sets with Rir persists both in document_json and sets.rir
        Guid exId = Guid.NewGuid();
        ExercisePlan plan = new(exId, "Жим", 3, 8, 12, 60m, 2.5m, 120);
        WorkoutDocument workout = new(Guid.NewGuid(), Guid.Empty, 0, new WorkoutPlan(Guid.NewGuid(), "А", [plan]),
            DateTimeOffset.UtcNow, DateTimeOffset.UtcNow,
            [new SetInput(Guid.NewGuid(), exId, 60m, 10, false, false, false, Rir: 2)], 1,
            IsDeload: false, MesocycleNumber: 1, MesocycleWeek: 2, TargetRir: "2");
        await repo.SaveWorkoutAsync(workout);

        WorkoutDocument? loaded = await repo.GetWorkoutByIdAsync(workout.Id);
        Assert.NotNull(loaded);
        Assert.Equal(2, Assert.Single(loaded.Sets).Rir);
        Assert.Equal(1, loaded.MesocycleNumber);
        Assert.Equal(2, loaded.MesocycleWeek);
        Assert.Equal("2", loaded.TargetRir);

        // Verify ValidateTrainingBackup rejects invalid double-progression bounds
        TrainingLibrary invalidDouble = new(
            [new PoolExercise("curl", "Бицепс", 3, 20m, 2.5m, Mode: TrainingProgression.DOUBLE, MinReps: 12, MaxReps: 8)],
            [], new());
        SportBackup invalidBackup = new(2, DateTimeOffset.UtcNow, null, [], [], [], [], [], [], invalidDouble);
        await Assert.ThrowsAsync<InvalidDataException>(() => repo.ImportBackupAsync(invalidBackup));
    }

    [Fact]
    public async Task LegacyPoundsMigrateOnceForLocalDataAndBackupsAsync()
    {
        SqliteSportRepository repo = new(_dbPath);
        await repo.InitializeAsync();
        ProfileInput legacy = new("Иван", 30, null, 200m, "Сила", "UTC", Units: "lb");
        MeasurementInput item = new(Guid.NewGuid(), DateTimeOffset.UtcNow, 210m, null);
        await repo.AddMeasurementAsync(item);
        await using (Microsoft.Data.Sqlite.SqliteConnection connection = new($"Data Source={_dbPath}"))
        {
            await connection.OpenAsync();
            await using Microsoft.Data.Sqlite.SqliteCommand insert = connection.CreateCommand();
            insert.CommandText = "INSERT INTO profile VALUES(1, 0, @json)";
            insert.Parameters.AddWithValue("@json", System.Text.Json.JsonSerializer.Serialize(legacy));
            await insert.ExecuteNonQueryAsync();
        }
        await repo.InitializeAsync();
        await repo.InitializeAsync();
        SportBackup migrated = await repo.ExportBackupAsync();
        Assert.True(migrated.Profile!.BodyMassInKg);
        Assert.Equal(90.718474m, migrated.Profile.Weight);
        Assert.Equal(95.2543977m, Assert.Single(migrated.Measurements).Weight);
        await repo.ImportBackupAsync(migrated with { Profile = legacy, Measurements = [item] });
        await repo.ImportBackupAsync(await repo.ExportBackupAsync());
        Assert.Equal(90.718474m, (await repo.GetProfileAsync()).Weight);
        Assert.Equal(95.2543977m, Assert.Single(await repo.GetMeasurementsAsync()).Weight);
    }

    [Fact]
    public async Task RejectsInvalidTrainingWithoutReplacingLocalDataAsync()
    {
        SqliteSportRepository repo = new(_dbPath);
        await repo.InitializeAsync();
        SportBackup empty = await repo.ExportBackupAsync();
        await repo.AddMeasurementAsync(new(Guid.NewGuid(), DateTimeOffset.UtcNow, 70m, null));
        TrainingLibrary library = empty.Training!;
        TrainingLibrary[] invalid =
        [
            library with { Mesocycle = new(WorkingWeeks: 0) },
            library with { Mesocycle = new(CurrentWeek: 6) },
            library with { Mesocycle = new(DeloadWeightFactor: 1.1m) },
            library with { Mesocycle = new(DeloadSetFactor: 0m) },
            library with { Exercises = [new("press", "Жим", 0, 60, RepsByStage: [10])] },
            library with { Exercises = [new("press", "Жим", 2, 60, RepsByStage: [-1])] },
            library with { Exercises = [new("press", "Жим", 2, 60, RepsByStage: [10, 8], SetsByStage: [3])] },
            library with { Exercises = [new("press", "Жим", 2, 60, RepsByStage: [10, 8], SetsByStage: [3, 0])] }
        ];
        foreach (TrainingLibrary training in invalid)
        {
            await Assert.ThrowsAsync<InvalidDataException>(() => repo.ImportBackupAsync(empty with { Training = training }));
        }
        Assert.Single(await repo.GetMeasurementsAsync());
    }

    [Fact]
    public async Task BackupPreservesStageSpecificSetsAndCurrentStageAsync()
    {
        SqliteSportRepository repo = new(_dbPath);
        await repo.InitializeAsync();
        SportBackup empty = await repo.ExportBackupAsync();
        PoolExercise press = new("press", "Жим", 2, 60, RepsByStage: [10, 8], SetsByStage: [2, 4]);
        TrainingLibrary training = new([press], [], new() { [press.Key] = new(Stage: 1) });
        await repo.ImportBackupAsync(empty with { Training = training });
        await repo.ImportBackupAsync(await repo.ExportBackupAsync());
        TrainingLibrary restored = await repo.GetTrainingLibraryAsync();
        PoolExercise exercise = Assert.Single(restored.Exercises);
        Assert.Equal([2, 4], exercise.SetsByStage);
        Assert.Equal(4, TrainingProgression.Resolve(exercise, restored.ProgressFor(press.Key)).Sets);
    }

    [Fact]
    public async Task WorkoutDeletionCascadesAfterReopeningDatabaseAsync()
    {
        SqliteSportRepository repo = new(_dbPath);
        await repo.InitializeAsync();
        ExercisePlan exercise = new(Guid.NewGuid(), "Жим", 3, 8, 12, 60, 2.5m, 120, CanonicalKey: "press");
        WorkoutDocument workout = new(Guid.NewGuid(), Guid.Empty, 0, new WorkoutPlan(Guid.NewGuid(), "Сила", [exercise]),
            DateTimeOffset.UtcNow, DateTimeOffset.UtcNow,
            [new SetInput(Guid.NewGuid(), exercise.Id, 60, 10, false, false, false)], 1);
        await repo.SaveWorkoutAsync(workout);
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        await repo.DeleteWorkoutAsync(workout.Id);
        await using Microsoft.Data.Sqlite.SqliteConnection connection = new($"Data Source={_dbPath}");
        await connection.OpenAsync();
        await using Microsoft.Data.Sqlite.SqliteCommand count = connection.CreateCommand();
        count.CommandText = "SELECT COUNT(*) FROM sets";
        Assert.Equal(0L, await count.ExecuteScalarAsync());
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        if (File.Exists(_dbPath)) { File.Delete(_dbPath); }
    }
}
