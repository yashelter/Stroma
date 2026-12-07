using Stroma.Core;

namespace Stroma.Tests;

public sealed class SqliteRepositoryTests : IDisposable
{
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"sport-test-{Guid.NewGuid():N}.db");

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
        Assert.Equal(new[] { 12, 10, 8 }, exercise.RepsByStage);
        Assert.Equal(program.Workouts.Count, initial.Workouts.Count);
        Assert.Contains(initial.Exercises, e => e.Name == "Разгибания на трицепс");
        WorkoutDocument migrated = Assert.IsType<WorkoutDocument>(await repo.GetActiveWorkoutAsync());
        Assert.Equal(active.Id, migrated.Id);
        Assert.Equal(60m, Assert.Single(migrated.Sets).Weight);
        Assert.Equal(exercise.Key, TrainingMigration.HistoryKey(migrated, migrated.Plan.Exercises.Find(e => e.Id == bench.Id)!));

        ExerciseProgress accepted = new(Revision: 1, Stage: 1);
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

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        if (File.Exists(_dbPath)) { File.Delete(_dbPath); }
    }
}
