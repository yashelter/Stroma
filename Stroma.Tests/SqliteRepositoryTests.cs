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
        SetInput set1 = new(Guid.NewGuid(), exId, 40m, 10, 2, false, false, false);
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

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        if (File.Exists(_dbPath)) { File.Delete(_dbPath); }
    }
}
