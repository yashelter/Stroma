using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Stroma.Core;

public sealed class SqliteSportRepository(string dbPath) : ISportRepository
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };
    private readonly string _connectionString = new SqliteConnectionStringBuilder { DataSource = dbPath, Mode = SqliteOpenMode.ReadWriteCreate }.ToString();

    private async Task<SqliteConnection> OpenConnectionAsync(CancellationToken ct)
    {
        SqliteConnection connection = new(_connectionString);
        try
        {
            await connection.OpenAsync(ct);
            await using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "PRAGMA foreign_keys=ON; PRAGMA busy_timeout=5000;";
            await command.ExecuteNonQueryAsync(ct);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        await using SqliteConnection conn = await OpenConnectionAsync(ct);

        const string sql = @"
PRAGMA journal_mode=WAL;

CREATE TABLE IF NOT EXISTS profile (
    id INTEGER PRIMARY KEY CHECK (id = 1),
    version INTEGER NOT NULL,
    document_json TEXT NOT NULL
);

CREATE TABLE IF NOT EXISTS training_library (
    id INTEGER PRIMARY KEY CHECK (id = 1),
    version INTEGER NOT NULL,
    document_json TEXT NOT NULL
);

CREATE TABLE IF NOT EXISTS programs (
    id TEXT NOT NULL,
    version INTEGER NOT NULL,
    name TEXT NOT NULL,
    is_active INTEGER NOT NULL DEFAULT 0,
    created_at TEXT NOT NULL,
    document_json TEXT NOT NULL,
    PRIMARY KEY (id, version)
);
CREATE INDEX IF NOT EXISTS ix_programs_active ON programs(is_active, version DESC);

CREATE TABLE IF NOT EXISTS workouts (
    id TEXT PRIMARY KEY,
    program_id TEXT NOT NULL,
    program_version INTEGER NOT NULL,
    cycle_number INTEGER NOT NULL,
    plan_name TEXT NOT NULL,
    started_at TEXT NOT NULL,
    completed_at TEXT NULL,
    document_json TEXT NOT NULL
);
CREATE INDEX IF NOT EXISTS ix_workouts_started ON workouts(started_at DESC);
CREATE INDEX IF NOT EXISTS ix_workouts_completed ON workouts(completed_at);

CREATE TABLE IF NOT EXISTS sets (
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
    order_index INTEGER NOT NULL DEFAULT 0,
    rir INTEGER NULL,
    FOREIGN KEY (workout_id) REFERENCES workouts(id) ON DELETE CASCADE
);
CREATE INDEX IF NOT EXISTS ix_sets_workout ON sets(workout_id, order_index);
CREATE INDEX IF NOT EXISTS ix_sets_exercise ON sets(exercise_id);

CREATE TABLE IF NOT EXISTS cardio_sessions (
    id TEXT PRIMARY KEY,
    at TEXT NOT NULL,
    type TEXT NOT NULL,
    minutes INTEGER NOT NULL,
    distance REAL NULL,
    document_json TEXT NOT NULL
);
CREATE INDEX IF NOT EXISTS ix_cardio_at ON cardio_sessions(at DESC);

CREATE TABLE IF NOT EXISTS body_measurements (
    id TEXT PRIMARY KEY,
    at TEXT NOT NULL,
    weight REAL NULL,
    waist REAL NULL,
    document_json TEXT NOT NULL
);
CREATE INDEX IF NOT EXISTS ix_measurements_at ON body_measurements(at DESC);

CREATE TABLE IF NOT EXISTS nutrition_entries (
    id TEXT PRIMARY KEY,
    at TEXT NOT NULL,
    calories INTEGER NULL,
    document_json TEXT NOT NULL
);
CREATE INDEX IF NOT EXISTS ix_nutrition_at ON nutrition_entries(at DESC);

CREATE TABLE IF NOT EXISTS custom_exercises (
    name TEXT PRIMARY KEY COLLATE NOCASE,
    is_custom INTEGER NOT NULL DEFAULT 1,
    is_favorite INTEGER NOT NULL DEFAULT 0,
    document_json TEXT NOT NULL
);";
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync(ct);

        await EnsureSetsRirColumnAsync(conn, ct);
        await MigrateBodyMassAsync(conn, ct);
    }

    private async Task MigrateBodyMassAsync(SqliteConnection conn, CancellationToken ct)
    {
        await using SqliteTransaction tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct);
        ProfileInput profile = await GetProfileAsync(ct);
        if (profile is { Units: "lb", BodyMassInKg: false })
        {
            await SaveProfileAsync(conn, tx, ConvertProfileToKg(profile), ct);
            foreach (MeasurementInput measurement in await GetMeasurementsAsync(ct))
            {
                await AddMeasurementAsync(conn, tx, ConvertMeasurementToKg(measurement), ct);
            }
        }
        await tx.CommitAsync(ct);
    }

    private static ProfileInput ConvertProfileToKg(ProfileInput profile) =>
        profile with { Weight = ProgressAnalytics.ConvertMass(profile.Weight, "lb", "kg"), BodyMassInKg = true };

    private static MeasurementInput ConvertMeasurementToKg(MeasurementInput measurement) =>
        measurement with { Weight = ProgressAnalytics.ConvertMass(measurement.Weight, "lb", "kg") };

    private static async Task EnsureSetsRirColumnAsync(SqliteConnection conn, CancellationToken ct)
    {
        await using SqliteCommand pragma = conn.CreateCommand();
        pragma.CommandText = "PRAGMA table_info(sets);";
        bool hasRir = false;
        await using (SqliteDataReader reader = await pragma.ExecuteReaderAsync(ct))
        {
            while (await reader.ReadAsync(ct))
            {
                if (string.Equals(reader.GetString(1), "rir", StringComparison.OrdinalIgnoreCase))
                {
                    hasRir = true;
                    break;
                }
            }
        }
        if (!hasRir)
        {
            await using SqliteCommand alter = conn.CreateCommand();
            alter.CommandText = "ALTER TABLE sets ADD COLUMN rir INTEGER NULL;";
            await alter.ExecuteNonQueryAsync(ct);
        }
    }

    public async Task<ProfileInput> GetProfileAsync(CancellationToken ct = default)
    {
        await using SqliteConnection conn = await OpenConnectionAsync(ct);
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT document_json FROM profile WHERE id = 1";
        object? raw = await cmd.ExecuteScalarAsync(ct);
        if (raw is string json)
        {
            ProfileInput? parsed = JsonSerializer.Deserialize<ProfileInput>(json, JsonOptions);
            if (parsed != null) { return parsed; }
        }
        return new ProfileInput("", null, null, null, "Гипертрофия", TimeZoneInfo.Local.Id);
    }

    public async Task SaveProfileAsync(ProfileInput profile, CancellationToken ct = default)
    {
        await using SqliteConnection conn = await OpenConnectionAsync(ct);
        await SaveProfileAsync(conn, null, profile, ct);
    }

    public async Task SaveInitialProfileAsync(ProfileInput profile, MeasurementInput measurement, CancellationToken ct = default)
    {
        await using SqliteConnection conn = await OpenConnectionAsync(ct);
        await using SqliteTransaction tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct);
        await SaveProfileAsync(conn, tx, profile, ct);
        await AddMeasurementAsync(conn, tx, measurement, ct);
        await tx.CommitAsync(ct);
    }

    private static async Task SaveProfileAsync(SqliteConnection conn, SqliteTransaction? tx, ProfileInput profile, CancellationToken ct)
    {
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = @"
INSERT INTO profile (id, version, document_json) VALUES (1, @v, @json)
ON CONFLICT(id) DO UPDATE SET version = excluded.version, document_json = excluded.document_json;";
        cmd.Parameters.AddWithValue("@v", profile.Version);
        cmd.Parameters.AddWithValue("@json", JsonSerializer.Serialize(profile with { BodyMassInKg = true }, JsonOptions));
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<IReadOnlyList<ProgramDocument>> GetProgramsAsync(CancellationToken ct = default)
    {
        await using SqliteConnection conn = await OpenConnectionAsync(ct);
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = @"
SELECT p.document_json FROM programs p
INNER JOIN (SELECT id, MAX(version) AS max_v FROM programs GROUP BY id) latest
ON p.id = latest.id AND p.version = latest.max_v
ORDER BY p.is_active DESC, p.created_at DESC;";
        List<ProgramDocument> list = new();
        await using SqliteDataReader reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            ProgramDocument? doc = JsonSerializer.Deserialize<ProgramDocument>(reader.GetString(0), JsonOptions);
            if (doc != null) { list.Add(doc); }
        }
        return list;
    }

    public async Task<ProgramDocument?> GetActiveProgramAsync(CancellationToken ct = default)
    {
        await using SqliteConnection conn = await OpenConnectionAsync(ct);
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT document_json FROM programs WHERE is_active = 1 ORDER BY version DESC LIMIT 1";
        object? raw = await cmd.ExecuteScalarAsync(ct);
        if (raw is string json)
        {
            return JsonSerializer.Deserialize<ProgramDocument>(json, JsonOptions);
        }
        IReadOnlyList<ProgramDocument> all = await GetProgramsAsync(ct);
        return all.FirstOrDefault();
    }

    public async Task SaveProgramAsync(ProgramDocument program, bool setActive = true, CancellationToken ct = default)
    {
        await using SqliteConnection conn = await OpenConnectionAsync(ct);
        await using SqliteTransaction tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct);
        await SaveProgramAsync(conn, tx, program, setActive, ct);
        await tx.CommitAsync(ct);
    }

    private static async Task SaveProgramAsync(SqliteConnection conn, SqliteTransaction tx, ProgramDocument program, bool setActive, CancellationToken ct)
    {
        if (setActive)
        {
            await using SqliteCommand deactivate = conn.CreateCommand();
            deactivate.Transaction = tx;
            deactivate.CommandText = "UPDATE programs SET is_active = 0 WHERE is_active = 1";
            await deactivate.ExecuteNonQueryAsync(ct);
        }

        await using SqliteCommand insert = conn.CreateCommand();
        insert.Transaction = tx;
        insert.CommandText = @"
INSERT INTO programs (id, version, name, is_active, created_at, document_json)
VALUES (@id, @v, @name, @active, @created, @json)
ON CONFLICT(id, version) DO UPDATE SET name = excluded.name, is_active = excluded.is_active, document_json = excluded.document_json;";
        insert.Parameters.AddWithValue("@id", program.Id.ToString());
        insert.Parameters.AddWithValue("@v", program.Version);
        insert.Parameters.AddWithValue("@name", program.Name);
        insert.Parameters.AddWithValue("@active", setActive ? 1 : 0);
        insert.Parameters.AddWithValue("@created", (program.CreatedAt ?? DateTimeOffset.UtcNow).ToString("O"));
        insert.Parameters.AddWithValue("@json", JsonSerializer.Serialize(program, JsonOptions));
        await insert.ExecuteNonQueryAsync(ct);
    }

    public async Task<TrainingLibrary> GetTrainingLibraryAsync(CancellationToken ct = default)
    {
        await using SqliteConnection conn = await OpenConnectionAsync(ct);
        await using SqliteCommand read = conn.CreateCommand();
        read.CommandText = "SELECT document_json FROM training_library WHERE id = 1;";
        if (await read.ExecuteScalarAsync(ct) is string json)
        {
            return TrainingMigration.RemoveRetiredStarter(JsonSerializer.Deserialize<TrainingLibrary>(json, JsonOptions)!);
        }

        ProfileInput profile = await GetProfileAsync(ct);
        TrainingLibrary initial = TrainingMigration.FromProgram(await GetActiveProgramAsync(ct), profile.Units);
        await InsertTrainingLibraryAsync(conn, null, initial, ct);
        string saved = (string)(await read.ExecuteScalarAsync(ct))!;
        return TrainingMigration.RemoveRetiredStarter(JsonSerializer.Deserialize<TrainingLibrary>(saved, JsonOptions)!);
    }

    public async Task<bool> TrySaveTrainingLibraryAsync(TrainingLibrary library, CancellationToken ct = default)
    {
        await using SqliteConnection conn = await OpenConnectionAsync(ct);
        return await TrySaveTrainingLibraryAsync(conn, null, library, ct);
    }

    public async Task<bool> TrySaveCompletedWorkoutAsync(WorkoutDocument workout, TrainingLibrary? updatedTraining, CancellationToken ct = default)
    {
        await using SqliteConnection conn = await OpenConnectionAsync(ct);
        await using SqliteTransaction tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct);
        WorkoutDocument? current = await ReadWorkoutTxAsync(conn, tx, workout.Id, ct);
        if (workout.CompletedAt == null || current == null || current.Version + 1 != workout.Version ||
            updatedTraining != null && !await TrySaveTrainingLibraryAsync(conn, tx, updatedTraining, ct))
        {
            return false;
        }
        await UpsertWorkoutRowAsync(conn, tx, workout, ct);
        await tx.CommitAsync(ct);
        return true;
    }

    private static async Task<bool> TrySaveTrainingLibraryAsync(SqliteConnection conn, SqliteTransaction? tx,
        TrainingLibrary library, CancellationToken ct)
    {
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "UPDATE training_library SET version = @next, document_json = @json WHERE id = 1 AND version = @current;";
        cmd.Parameters.AddWithValue("@current", library.Version);
        cmd.Parameters.AddWithValue("@next", library.Version + 1);
        cmd.Parameters.AddWithValue("@json", JsonSerializer.Serialize(library with { Version = library.Version + 1 }, JsonOptions));
        return await cmd.ExecuteNonQueryAsync(ct) == 1;
    }

    private static async Task InsertTrainingLibraryAsync(SqliteConnection conn, SqliteTransaction? tx, TrainingLibrary library, CancellationToken ct)
    {
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "INSERT INTO training_library (id, version, document_json) VALUES (1, @version, @json) ON CONFLICT(id) DO NOTHING;";
        cmd.Parameters.AddWithValue("@version", library.Version);
        cmd.Parameters.AddWithValue("@json", JsonSerializer.Serialize(library, JsonOptions));
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<WorkoutDocument?> GetActiveWorkoutAsync(CancellationToken ct = default)
    {
        await using SqliteConnection conn = await OpenConnectionAsync(ct);
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT document_json FROM workouts WHERE completed_at IS NULL ORDER BY started_at DESC LIMIT 1";
        object? raw = await cmd.ExecuteScalarAsync(ct);
        return raw is string json ? JsonSerializer.Deserialize<WorkoutDocument>(json, JsonOptions) : null;
    }

    public async Task<WorkoutDocument?> GetWorkoutByIdAsync(Guid id, CancellationToken ct = default)
    {
        await using SqliteConnection conn = await OpenConnectionAsync(ct);
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT document_json FROM workouts WHERE id = @id";
        cmd.Parameters.AddWithValue("@id", id.ToString());
        object? raw = await cmd.ExecuteScalarAsync(ct);
        return raw is string json ? JsonSerializer.Deserialize<WorkoutDocument>(json, JsonOptions) : null;
    }

    public async Task<IReadOnlyList<WorkoutDocument>> GetWorkoutHistoryAsync(CancellationToken ct = default)
    {
        await using SqliteConnection conn = await OpenConnectionAsync(ct);
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT document_json FROM workouts ORDER BY started_at DESC";
        List<WorkoutDocument> list = new();
        await using SqliteDataReader reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            WorkoutDocument? doc = JsonSerializer.Deserialize<WorkoutDocument>(reader.GetString(0), JsonOptions);
            if (doc != null) { list.Add(doc); }
        }
        return list;
    }

    public Task DeleteWorkoutAsync(Guid workoutId, CancellationToken ct = default) =>
        DeleteAsync("DELETE FROM workouts WHERE id = @id", workoutId, ct);

    public async Task DiscardActiveWorkoutAsync(CancellationToken ct = default)
    {
        await using SqliteConnection conn = await OpenConnectionAsync(ct);
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM workouts WHERE id = (SELECT id FROM workouts WHERE completed_at IS NULL ORDER BY started_at DESC LIMIT 1)";
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public Task DeleteMeasurementAsync(Guid id, CancellationToken ct = default) =>
        DeleteAsync("DELETE FROM body_measurements WHERE id = @id", id, ct);

    public Task DeleteCardioAsync(Guid id, CancellationToken ct = default) =>
        DeleteAsync("DELETE FROM cardio_sessions WHERE id = @id", id, ct);

    public Task DeleteNutritionAsync(Guid id, CancellationToken ct = default) =>
        DeleteAsync("DELETE FROM nutrition_entries WHERE id = @id", id, ct);

    private async Task DeleteAsync(string sql, Guid id, CancellationToken ct)
    {
        await using SqliteConnection conn = await OpenConnectionAsync(ct);
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.Parameters.AddWithValue("@id", id.ToString());
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task SaveWorkoutAsync(WorkoutDocument workout, CancellationToken ct = default)
    {
        LegacyExerciseKeys? legacyKeys = workout.Sets.Count > 0 && workout.Plan.Exercises.Any(e => !e.ProgressRevision.HasValue)
            ? (await GetTrainingLibraryAsync(ct)).LegacyKeys
            : null;
        await using SqliteConnection conn = await OpenConnectionAsync(ct);
        await using SqliteTransaction tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct);
        await SaveWorkoutAsync(conn, tx, workout, legacyKeys, ct);
        await tx.CommitAsync(ct);
    }

    private static async Task SaveWorkoutAsync(SqliteConnection conn, SqliteTransaction tx, WorkoutDocument workout, LegacyExerciseKeys? legacyKeys, CancellationToken ct)
    {
        await UpsertWorkoutRowAsync(conn, tx, workout, ct);

        await using SqliteCommand clearSets = conn.CreateCommand();
        clearSets.Transaction = tx;
        clearSets.CommandText = "DELETE FROM sets WHERE workout_id = @wid";
        clearSets.Parameters.AddWithValue("@wid", workout.Id.ToString());
        await clearSets.ExecuteNonQueryAsync(ct);

        for (int i = 0; i < workout.Sets.Count; i++)
        {
            SetInput s = workout.Sets[i];
            ExercisePlan? plan = workout.Plan.Exercises.Find(e => e.Id == s.ExerciseId);
            string? key = plan == null ? null : TrainingMigration.HistoryKey(workout, plan, legacyKeys);
            await InsertSetRowAsync(conn, tx, workout.Id, s, key, i, ct);
        }
    }

    public async Task UpsertSetAsync(Guid workoutId, SetInput set, string? canonicalKey = null, int orderIndex = 0, CancellationToken ct = default)
    {
        await using SqliteConnection conn = await OpenConnectionAsync(ct);
        await using SqliteTransaction tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct);

        WorkoutDocument? workout = await ReadWorkoutTxAsync(conn, tx, workoutId, ct);
        if (workout == null) { throw new InvalidOperationException("Workout not found."); }

        List<SetInput> sets = workout.Sets.ToList();
        int idx = sets.FindIndex(x => x.Id == set.Id);
        if (idx >= 0) { sets[idx] = set; }
        else { sets.Add(set); }

        WorkoutDocument updated = workout with { Sets = sets, Version = workout.Version + 1 };
        await UpsertWorkoutRowAsync(conn, tx, updated, ct);
        await InsertSetRowAsync(conn, tx, workoutId, set, canonicalKey, idx >= 0 ? idx : sets.Count - 1, ct);

        await tx.CommitAsync(ct);
    }

    public async Task DeleteSetAsync(Guid workoutId, Guid setId, CancellationToken ct = default)
    {
        await using SqliteConnection conn = await OpenConnectionAsync(ct);
        await using SqliteTransaction tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct);

        WorkoutDocument? workout = await ReadWorkoutTxAsync(conn, tx, workoutId, ct);
        if (workout != null)
        {
            WorkoutDocument updated = workout with
            {
                Sets = workout.Sets.Where(x => x.Id != setId).ToList(),
                Version = workout.Version + 1
            };
            await UpsertWorkoutRowAsync(conn, tx, updated, ct);
        }

        await using SqliteCommand del = conn.CreateCommand();
        del.Transaction = tx;
        del.CommandText = "DELETE FROM sets WHERE id = @sid AND workout_id = @wid";
        del.Parameters.AddWithValue("@sid", setId.ToString());
        del.Parameters.AddWithValue("@wid", workoutId.ToString());
        await del.ExecuteNonQueryAsync(ct);

        await tx.CommitAsync(ct);
    }

    public async Task<IReadOnlyList<MeasurementInput>> GetMeasurementsAsync(CancellationToken ct = default)
        => await ReadJsonListAsync<MeasurementInput>("SELECT document_json FROM body_measurements ORDER BY at DESC", ct);

    public async Task AddMeasurementAsync(MeasurementInput item, CancellationToken ct = default)
    {
        await using SqliteConnection conn = await OpenConnectionAsync(ct);
        await AddMeasurementAsync(conn, null, item, ct);
    }

    private static async Task AddMeasurementAsync(SqliteConnection conn, SqliteTransaction? tx, MeasurementInput item, CancellationToken ct)
    {
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = @"
INSERT INTO body_measurements (id, at, weight, waist, document_json)
VALUES (@id, @at, @w, @waist, @json)
ON CONFLICT(id) DO UPDATE SET at = excluded.at, weight = excluded.weight, waist = excluded.waist, document_json = excluded.document_json;";
        cmd.Parameters.AddWithValue("@id", item.Id.ToString());
        cmd.Parameters.AddWithValue("@at", item.At.ToString("O"));
        cmd.Parameters.AddWithValue("@w", (object?)item.Weight ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@waist", (object?)item.Waist ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@json", JsonSerializer.Serialize(item, JsonOptions));
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<IReadOnlyList<CardioInput>> GetCardioAsync(CancellationToken ct = default)
        => await ReadJsonListAsync<CardioInput>("SELECT document_json FROM cardio_sessions ORDER BY at DESC", ct);

    public async Task AddCardioAsync(CardioInput item, CancellationToken ct = default)
    {
        await using SqliteConnection conn = await OpenConnectionAsync(ct);
        await AddCardioAsync(conn, null, item, ct);
    }

    private static async Task AddCardioAsync(SqliteConnection conn, SqliteTransaction? tx, CardioInput item, CancellationToken ct)
    {
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = @"
INSERT INTO cardio_sessions (id, at, type, minutes, distance, document_json)
VALUES (@id, @at, @type, @min, @dist, @json)
ON CONFLICT(id) DO UPDATE SET at = excluded.at, type = excluded.type, minutes = excluded.minutes, distance = excluded.distance, document_json = excluded.document_json;";
        cmd.Parameters.AddWithValue("@id", item.Id.ToString());
        cmd.Parameters.AddWithValue("@at", item.At.ToString("O"));
        cmd.Parameters.AddWithValue("@type", item.Type);
        cmd.Parameters.AddWithValue("@min", item.Minutes);
        cmd.Parameters.AddWithValue("@dist", (object?)item.Distance ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@json", JsonSerializer.Serialize(item, JsonOptions));
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<IReadOnlyList<NutritionInput>> GetNutritionAsync(CancellationToken ct = default)
        => await ReadJsonListAsync<NutritionInput>("SELECT document_json FROM nutrition_entries ORDER BY at DESC", ct);

    public async Task AddNutritionAsync(NutritionInput item, CancellationToken ct = default)
    {
        await using SqliteConnection conn = await OpenConnectionAsync(ct);
        await AddNutritionAsync(conn, null, item, ct);
    }

    private static async Task AddNutritionAsync(SqliteConnection conn, SqliteTransaction? tx, NutritionInput item, CancellationToken ct)
    {
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = @"
INSERT INTO nutrition_entries (id, at, calories, document_json)
VALUES (@id, @at, @cal, @json)
ON CONFLICT(id) DO UPDATE SET at = excluded.at, calories = excluded.calories, document_json = excluded.document_json;";
        cmd.Parameters.AddWithValue("@id", item.Id.ToString());
        cmd.Parameters.AddWithValue("@at", item.At.ToString("O"));
        cmd.Parameters.AddWithValue("@cal", (object?)item.Calories ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@json", JsonSerializer.Serialize(item, JsonOptions));
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<IReadOnlyList<ExerciseInfo>> GetCustomExercisesAsync(CancellationToken ct = default)
        => await ReadJsonListAsync<ExerciseInfo>("SELECT document_json FROM custom_exercises ORDER BY is_favorite DESC, name ASC", ct);

    public async Task SaveCustomExerciseAsync(ExerciseInfo info, CancellationToken ct = default)
    {
        await using SqliteConnection conn = await OpenConnectionAsync(ct);
        await SaveCustomExerciseAsync(conn, null, info, ct);
    }

    private static async Task SaveCustomExerciseAsync(SqliteConnection conn, SqliteTransaction? tx, ExerciseInfo info, CancellationToken ct)
    {
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = @"
INSERT INTO custom_exercises (name, is_custom, is_favorite, document_json)
VALUES (@name, @custom, @fav, @json)
ON CONFLICT(name) DO UPDATE SET is_custom = excluded.is_custom, is_favorite = excluded.is_favorite, document_json = excluded.document_json;";
        cmd.Parameters.AddWithValue("@name", info.Name.Trim());
        cmd.Parameters.AddWithValue("@custom", info.IsCustom ? 1 : 0);
        cmd.Parameters.AddWithValue("@fav", info.IsFavorite ? 1 : 0);
        cmd.Parameters.AddWithValue("@json", JsonSerializer.Serialize(info, JsonOptions));
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task DeleteCustomExerciseAsync(string name, CancellationToken ct = default)
    {
        await using SqliteConnection conn = await OpenConnectionAsync(ct);
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM custom_exercises WHERE name = @name";
        cmd.Parameters.AddWithValue("@name", name.Trim());
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<SportBackup> ExportBackupAsync(CancellationToken ct = default)
    {
        ProfileInput profile = await GetProfileAsync(ct);
        IReadOnlyList<ProgramDocument> programs = await GetProgramsAsync(ct);
        IReadOnlyList<WorkoutDocument> workouts = await GetWorkoutHistoryAsync(ct);
        IReadOnlyList<MeasurementInput> measurements = await GetMeasurementsAsync(ct);
        IReadOnlyList<CardioInput> cardio = await GetCardioAsync(ct);
        IReadOnlyList<NutritionInput> nutrition = await GetNutritionAsync(ct);
        IReadOnlyList<ExerciseInfo> custom = await GetCustomExercisesAsync(ct);
        TrainingLibrary training = await GetTrainingLibraryAsync(ct);
        return new SportBackup(2, DateTimeOffset.UtcNow, profile, programs.ToList(), workouts.ToList(), measurements.ToList(), cardio.ToList(), nutrition.ToList(), custom.ToList(), training);
    }

    public async Task ImportBackupAsync(SportBackup backup, CancellationToken ct = default)
    {
        if (backup.SchemaVersion is not (1 or 2) ||
            backup.Programs == null || backup.Workouts == null || backup.Measurements == null ||
            backup.Cardio == null || backup.Nutrition == null || backup.CustomExercises == null ||
            (backup.SchemaVersion == 2 && backup.Training == null))
        {
            throw new InvalidDataException("Invalid backup format.");
        }

        if (backup.Profile is { Units: "lb", BodyMassInKg: false } profile)
        {
            backup = backup with
            {
                Profile = ConvertProfileToKg(profile),
                Measurements = backup.Measurements.Select(ConvertMeasurementToKg).ToList()
            };
        }

        TrainingLibrary training = backup.Training ??
            TrainingMigration.FromProgram(backup.Programs.FirstOrDefault(), backup.Profile?.Units ?? "kg");
        if (training.Exercises == null || training.Workouts == null || training.Progress == null ||
            training.LegacyKeys is { Primary: null } or { Alternates: null })
        {
            throw new InvalidDataException("Invalid training library in backup.");
        }
        if (backup.Training != null)
        {
            ValidateTrainingBackup(training);
        }

        await using SqliteConnection conn = await OpenConnectionAsync(ct);
        await using SqliteTransaction tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct);
        await DeleteAllDataAsync(conn, tx, ct);
        if (backup.Profile != null) { await SaveProfileAsync(conn, tx, backup.Profile, ct); }
        for (int i = 0; i < backup.Programs.Count; i++)
        {
            await SaveProgramAsync(conn, tx, backup.Programs[i], setActive: i == 0, ct);
        }
        foreach (WorkoutDocument w in backup.Workouts) { await SaveWorkoutAsync(conn, tx, w, training.LegacyKeys, ct); }
        foreach (MeasurementInput m in backup.Measurements) { await AddMeasurementAsync(conn, tx, m, ct); }
        foreach (CardioInput c in backup.Cardio) { await AddCardioAsync(conn, tx, c, ct); }
        foreach (NutritionInput n in backup.Nutrition) { await AddNutritionAsync(conn, tx, n, ct); }
        foreach (ExerciseInfo e in backup.CustomExercises) { await SaveCustomExerciseAsync(conn, tx, e, ct); }
        await InsertTrainingLibraryAsync(conn, tx, training, ct);
        await tx.CommitAsync(ct);
    }

    private static void ValidateTrainingBackup(TrainingLibrary training)
    {
        if (training.Mesocycle is MesocycleState meso &&
            (meso.Number < 1 || meso.WorkingWeeks is < 2 or > 12 || meso.CurrentWeek < 1 ||
             meso.CurrentWeek > meso.WorkingWeeks || meso.DeloadWeightFactor is <= 0 or > 1 ||
             meso.DeloadSetFactor is <= 0 or > 1))
        {
            throw new InvalidDataException("Invalid mesocycle in backup.");
        }

        Dictionary<string, PoolExercise> exercises = new();
        if (training.Exercises.Any(e => e == null || string.IsNullOrWhiteSpace(e.Key) || string.IsNullOrWhiteSpace(e.Name) ||
                !TrainingImport.IsValid(e) || !exercises.TryAdd(e.Key, e)) ||
            training.Workouts.Any(w => w == null || string.IsNullOrWhiteSpace(w.Name) || w.ExerciseKeys == null ||
                w.ExerciseKeys.Any(key => key == null || !exercises.ContainsKey(key))))
        {
            throw new InvalidDataException("Invalid exercise references in backup.");
        }
        foreach ((string key, ExerciseProgress progress) in training.Progress)
        {
            if (!exercises.TryGetValue(key, out PoolExercise? exercise) || progress == null || progress.Stage < 0 ||
                progress.Stage >= (exercise.RepsByStage?.Count is > 0 ? exercise.RepsByStage.Count : 1) ||
                progress.CycleWeights is { } weights && (exercise.Mode != TrainingProgression.CYCLE ||
                    weights.Count != exercise.RepsByStage?.Count || weights.Any(w => w < 0)) ||
                progress.WorkingWeight is < 0 || progress.CycleStart is < 0 || progress.Cycle < 1 || progress.Revision < 0)
            {
                throw new InvalidDataException("Invalid exercise progression in backup.");
            }
        }
    }

    public async Task DeleteAllDataAsync(CancellationToken ct = default)
    {
        await using SqliteConnection conn = await OpenConnectionAsync(ct);
        await using SqliteTransaction tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct);
        await DeleteAllDataAsync(conn, tx, ct);
        await tx.CommitAsync(ct);
    }

    private static async Task DeleteAllDataAsync(SqliteConnection conn, SqliteTransaction? tx, CancellationToken ct)
    {
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = @"
DELETE FROM sets;
DELETE FROM workouts;
DELETE FROM programs;
DELETE FROM training_library;
DELETE FROM cardio_sessions;
DELETE FROM body_measurements;
DELETE FROM nutrition_entries;
DELETE FROM custom_exercises;
DELETE FROM profile;";
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private async Task<IReadOnlyList<T>> ReadJsonListAsync<T>(string sql, CancellationToken ct)
    {
        await using SqliteConnection conn = await OpenConnectionAsync(ct);
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        List<T> list = new();
        await using SqliteDataReader reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            T? item = JsonSerializer.Deserialize<T>(reader.GetString(0), JsonOptions);
            if (item != null) { list.Add(item); }
        }
        return list;
    }

    private static async Task<WorkoutDocument?> ReadWorkoutTxAsync(SqliteConnection conn, SqliteTransaction tx, Guid id, CancellationToken ct)
    {
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT document_json FROM workouts WHERE id = @id";
        cmd.Parameters.AddWithValue("@id", id.ToString());
        object? raw = await cmd.ExecuteScalarAsync(ct);
        return raw is string json ? JsonSerializer.Deserialize<WorkoutDocument>(json, JsonOptions) : null;
    }

    private static async Task UpsertWorkoutRowAsync(SqliteConnection conn, SqliteTransaction tx, WorkoutDocument w, CancellationToken ct)
    {
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = @"
INSERT INTO workouts (id, program_id, program_version, cycle_number, plan_name, started_at, completed_at, document_json)
VALUES (@id, @pid, @pv, @cycle, @pname, @start, @end, @json)
ON CONFLICT(id) DO UPDATE SET
    program_id = excluded.program_id,
    program_version = excluded.program_version,
    cycle_number = excluded.cycle_number,
    plan_name = excluded.plan_name,
    started_at = excluded.started_at,
    completed_at = excluded.completed_at,
    document_json = excluded.document_json;";
        cmd.Parameters.AddWithValue("@id", w.Id.ToString());
        cmd.Parameters.AddWithValue("@pid", w.ProgramId.ToString());
        cmd.Parameters.AddWithValue("@pv", w.ProgramVersion);
        cmd.Parameters.AddWithValue("@cycle", w.CycleNumber);
        cmd.Parameters.AddWithValue("@pname", w.Plan.Name);
        cmd.Parameters.AddWithValue("@start", w.StartedAt.ToString("O"));
        cmd.Parameters.AddWithValue("@end", (object?)w.CompletedAt?.ToString("O") ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@json", JsonSerializer.Serialize(w, JsonOptions));
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static async Task InsertSetRowAsync(SqliteConnection conn, SqliteTransaction tx, Guid workoutId, SetInput s, string? canonicalKey, int orderIndex, CancellationToken ct)
    {
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = @"
INSERT INTO sets (id, workout_id, exercise_id, canonical_key, weight, reps, warmup, pain, technique_issue, duration_seconds, distance, order_index, rir)
VALUES (@id, @wid, @eid, @ckey, @w, @reps, @wu, @pain, @tech, @dur, @dist, @ord, @rir)
ON CONFLICT(id) DO UPDATE SET
    canonical_key = excluded.canonical_key,
    weight = excluded.weight,
    reps = excluded.reps,
    warmup = excluded.warmup,
    pain = excluded.pain,
    technique_issue = excluded.technique_issue,
    duration_seconds = excluded.duration_seconds,
    distance = excluded.distance,
    order_index = excluded.order_index,
    rir = excluded.rir;";
        cmd.Parameters.AddWithValue("@id", s.Id.ToString());
        cmd.Parameters.AddWithValue("@wid", workoutId.ToString());
        cmd.Parameters.AddWithValue("@eid", s.ExerciseId.ToString());
        cmd.Parameters.AddWithValue("@ckey", (object?)canonicalKey ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@w", s.Weight);
        cmd.Parameters.AddWithValue("@reps", s.Reps);
        cmd.Parameters.AddWithValue("@wu", s.Warmup ? 1 : 0);
        cmd.Parameters.AddWithValue("@pain", s.Pain ? 1 : 0);
        cmd.Parameters.AddWithValue("@tech", s.TechniqueIssue ? 1 : 0);
        cmd.Parameters.AddWithValue("@dur", (object?)s.DurationSeconds ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@dist", (object?)s.Distance ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@ord", orderIndex);
        cmd.Parameters.AddWithValue("@rir", (object?)s.Rir ?? DBNull.Value);
        await cmd.ExecuteNonQueryAsync(ct);
    }
}
