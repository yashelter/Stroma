using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Stroma.Core;

public sealed class SqliteSportRepository(string dbPath) : ISportRepository
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };
    private readonly string _connectionString = new SqliteConnectionStringBuilder { DataSource = dbPath, Mode = SqliteOpenMode.ReadWriteCreate }.ToString();

    private SqliteConnection CreateConnection() => new(_connectionString);

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        await using SqliteConnection conn = CreateConnection();
        await conn.OpenAsync(ct);

        const string sql = @"
PRAGMA journal_mode=WAL;
PRAGMA foreign_keys=ON;

CREATE TABLE IF NOT EXISTS profile (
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
    rir INTEGER NULL,
    warmup INTEGER NOT NULL,
    pain INTEGER NOT NULL,
    technique_issue INTEGER NOT NULL,
    duration_seconds INTEGER NULL,
    distance REAL NULL,
    order_index INTEGER NOT NULL DEFAULT 0,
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
    }

    public async Task<ProfileInput> GetProfileAsync(CancellationToken ct = default)
    {
        await using SqliteConnection conn = CreateConnection();
        await conn.OpenAsync(ct);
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
        await using SqliteConnection conn = CreateConnection();
        await conn.OpenAsync(ct);
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = @"
INSERT INTO profile (id, version, document_json) VALUES (1, @v, @json)
ON CONFLICT(id) DO UPDATE SET version = excluded.version, document_json = excluded.document_json;";
        cmd.Parameters.AddWithValue("@v", profile.Version);
        cmd.Parameters.AddWithValue("@json", JsonSerializer.Serialize(profile, JsonOptions));
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<IReadOnlyList<ProgramDocument>> GetProgramsAsync(CancellationToken ct = default)
    {
        await using SqliteConnection conn = CreateConnection();
        await conn.OpenAsync(ct);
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
        await using SqliteConnection conn = CreateConnection();
        await conn.OpenAsync(ct);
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
        await using SqliteConnection conn = CreateConnection();
        await conn.OpenAsync(ct);
        await using Microsoft.Data.Sqlite.SqliteTransaction tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct);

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

        await tx.CommitAsync(ct);
    }

    public async Task<WorkoutDocument?> GetActiveWorkoutAsync(CancellationToken ct = default)
    {
        await using SqliteConnection conn = CreateConnection();
        await conn.OpenAsync(ct);
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT document_json FROM workouts WHERE completed_at IS NULL ORDER BY started_at DESC LIMIT 1";
        object? raw = await cmd.ExecuteScalarAsync(ct);
        return raw is string json ? JsonSerializer.Deserialize<WorkoutDocument>(json, JsonOptions) : null;
    }

    public async Task<WorkoutDocument?> GetWorkoutByIdAsync(Guid id, CancellationToken ct = default)
    {
        await using SqliteConnection conn = CreateConnection();
        await conn.OpenAsync(ct);
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT document_json FROM workouts WHERE id = @id";
        cmd.Parameters.AddWithValue("@id", id.ToString());
        object? raw = await cmd.ExecuteScalarAsync(ct);
        return raw is string json ? JsonSerializer.Deserialize<WorkoutDocument>(json, JsonOptions) : null;
    }

    public async Task<IReadOnlyList<WorkoutDocument>> GetWorkoutHistoryAsync(CancellationToken ct = default)
    {
        await using SqliteConnection conn = CreateConnection();
        await conn.OpenAsync(ct);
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

    public async Task SaveWorkoutAsync(WorkoutDocument workout, CancellationToken ct = default)
    {
        await using SqliteConnection conn = CreateConnection();
        await conn.OpenAsync(ct);
        await using SqliteTransaction tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct);

        await UpsertWorkoutRowAsync(conn, tx, workout, ct);

        await using SqliteCommand clearSets = conn.CreateCommand();
        clearSets.Transaction = tx;
        clearSets.CommandText = "DELETE FROM sets WHERE workout_id = @wid";
        clearSets.Parameters.AddWithValue("@wid", workout.Id.ToString());
        await clearSets.ExecuteNonQueryAsync(ct);

        for (int i = 0; i < workout.Sets.Count; i++)
        {
            SetInput s = workout.Sets[i];
            string? key = workout.Plan.Exercises.FirstOrDefault(e => e.Id == s.ExerciseId)?.CanonicalKey;
            await InsertSetRowAsync(conn, tx, workout.Id, s, key, i, ct);
        }

        await tx.CommitAsync(ct);
    }

    public async Task UpsertSetAsync(Guid workoutId, SetInput set, string? canonicalKey = null, int orderIndex = 0, CancellationToken ct = default)
    {
        await using SqliteConnection conn = CreateConnection();
        await conn.OpenAsync(ct);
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
        await using SqliteConnection conn = CreateConnection();
        await conn.OpenAsync(ct);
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
        await using SqliteConnection conn = CreateConnection();
        await conn.OpenAsync(ct);
        await using SqliteCommand cmd = conn.CreateCommand();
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
        await using SqliteConnection conn = CreateConnection();
        await conn.OpenAsync(ct);
        await using SqliteCommand cmd = conn.CreateCommand();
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
        await using SqliteConnection conn = CreateConnection();
        await conn.OpenAsync(ct);
        await using SqliteCommand cmd = conn.CreateCommand();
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
        await using SqliteConnection conn = CreateConnection();
        await conn.OpenAsync(ct);
        await using SqliteCommand cmd = conn.CreateCommand();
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
        await using SqliteConnection conn = CreateConnection();
        await conn.OpenAsync(ct);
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
        return new SportBackup(1, DateTimeOffset.UtcNow, profile, programs.ToList(), workouts.ToList(), measurements.ToList(), cardio.ToList(), nutrition.ToList(), custom.ToList());
    }

    public async Task ImportBackupAsync(SportBackup backup, CancellationToken ct = default)
    {
        await DeleteAllDataAsync(ct);
        if (backup.Profile != null) { await SaveProfileAsync(backup.Profile, ct); }
        for (int i = 0; i < backup.Programs.Count; i++)
        {
            await SaveProgramAsync(backup.Programs[i], setActive: i == 0, ct);
        }
        foreach (WorkoutDocument w in backup.Workouts) { await SaveWorkoutAsync(w, ct); }
        foreach (MeasurementInput m in backup.Measurements) { await AddMeasurementAsync(m, ct); }
        foreach (CardioInput c in backup.Cardio) { await AddCardioAsync(c, ct); }
        foreach (NutritionInput n in backup.Nutrition) { await AddNutritionAsync(n, ct); }
        foreach (ExerciseInfo e in backup.CustomExercises) { await SaveCustomExerciseAsync(e, ct); }
    }

    public async Task DeleteAllDataAsync(CancellationToken ct = default)
    {
        await using SqliteConnection conn = CreateConnection();
        await conn.OpenAsync(ct);
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = @"
DELETE FROM sets;
DELETE FROM workouts;
DELETE FROM programs;
DELETE FROM cardio_sessions;
DELETE FROM body_measurements;
DELETE FROM nutrition_entries;
DELETE FROM custom_exercises;
DELETE FROM profile;";
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private async Task<IReadOnlyList<T>> ReadJsonListAsync<T>(string sql, CancellationToken ct)
    {
        await using SqliteConnection conn = CreateConnection();
        await conn.OpenAsync(ct);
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
INSERT INTO sets (id, workout_id, exercise_id, canonical_key, weight, reps, rir, warmup, pain, technique_issue, duration_seconds, distance, order_index)
VALUES (@id, @wid, @eid, @ckey, @w, @reps, @rir, @wu, @pain, @tech, @dur, @dist, @ord)
ON CONFLICT(id) DO UPDATE SET
    weight = excluded.weight,
    reps = excluded.reps,
    rir = excluded.rir,
    warmup = excluded.warmup,
    pain = excluded.pain,
    technique_issue = excluded.technique_issue,
    duration_seconds = excluded.duration_seconds,
    distance = excluded.distance,
    order_index = excluded.order_index;";
        cmd.Parameters.AddWithValue("@id", s.Id.ToString());
        cmd.Parameters.AddWithValue("@wid", workoutId.ToString());
        cmd.Parameters.AddWithValue("@eid", s.ExerciseId.ToString());
        cmd.Parameters.AddWithValue("@ckey", (object?)canonicalKey ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@w", s.Weight);
        cmd.Parameters.AddWithValue("@reps", s.Reps);
        cmd.Parameters.AddWithValue("@rir", (object?)s.Rir ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@wu", s.Warmup ? 1 : 0);
        cmd.Parameters.AddWithValue("@pain", s.Pain ? 1 : 0);
        cmd.Parameters.AddWithValue("@tech", s.TechniqueIssue ? 1 : 0);
        cmd.Parameters.AddWithValue("@dur", (object?)s.DurationSeconds ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@dist", (object?)s.Distance ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@ord", orderIndex);
        await cmd.ExecuteNonQueryAsync(ct);
    }
}
