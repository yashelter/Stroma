using System.IO.Compression;
using Stroma.Core;

namespace Stroma.Tests;

public sealed class XlsxExporterTests
{
    [Fact]
    public void ExportsValidOpenXmlWorkbookWithAllSheets()
    {
        ProgramDocument prog = StarterProgram.Create();
        WorkoutDocument workout = new(
            Guid.NewGuid(), prog.Id, 1, prog.Workouts[0],
            DateTimeOffset.UtcNow.AddMinutes(-45), DateTimeOffset.UtcNow,
            new() { new(Guid.NewGuid(), prog.Workouts[0].Exercises[0].Id, 40m, 10, false, false, false) }, 1);

        SportBackup backup = new(1, DateTimeOffset.UtcNow,
            new("Test", 28, 178m, 78m, "Гипертрофия", "Europe/Moscow"),
            new() { prog }, new() { workout },
            new() { new(Guid.NewGuid(), DateTimeOffset.UtcNow, 78m, 82m) },
            new() { new(Guid.NewGuid(), DateTimeOffset.UtcNow, "Плавание", 30, 1000m, null, "Кроль") },
            new() { new(Guid.NewGuid(), DateTimeOffset.UtcNow, 2400, 160m, 70m, 260m, 7.5m, "Хорошее", 3) },
            new());

        byte[] bytes = XlsxExporter.Export(backup);
        Assert.True(bytes.Length > 500);

        using MemoryStream ms = new(bytes);
        using ZipArchive zip = new(ms, ZipArchiveMode.Read);
        Assert.NotNull(zip.GetEntry("xl/workbook.xml"));
        Assert.NotNull(zip.GetEntry("xl/worksheets/sheet1.xml"));
        Assert.NotNull(zip.GetEntry("xl/worksheets/sheet8.xml"));
        Assert.Null(zip.GetEntry("xl/worksheets/sheet9.xml"));
        Assert.DoesNotContain(XlsxExporter.BuildSheets(backup), sheet => sheet.Name == "Кардио");
    }

    [Fact]
    public void BuildSheetsIncludesDoubleProgressionDeloadAndMesocycleContextWithoutRir()
    {
        PoolExercise curl = new("curl", "Бицепс", 3, 20m, 2.5m, Mode: TrainingProgression.DOUBLE, MinReps: 8, MaxReps: 12);
        ExerciseProgress progress = new(Revision: 1, WorkingWeight: 22.5m);
        MesocycleState meso = new(Number: 2, WorkingWeeks: 5, CurrentWeek: 3, IsDeloadWeek: false);
        TrainingLibrary library = new([curl], [], new() { ["curl"] = progress }, Mesocycle: meso);

        ExercisePlan plan = TrainingProgression.Resolve(curl, progress);
        WorkoutDocument workout = new(
            Guid.NewGuid(), Guid.Empty, 0, new WorkoutPlan(Guid.NewGuid(), "А", [plan]),
            DateTimeOffset.UtcNow.AddMinutes(-30), DateTimeOffset.UtcNow,
            [new SetInput(Guid.NewGuid(), plan.Id, 22.5m, 10, false, false, false, Rir: 2)], 1,
            IsDeload: true, MesocycleNumber: 2, MesocycleWeek: 5, TargetRir: "4–5");

        SportBackup backup = new(2, DateTimeOffset.UtcNow,
            new("Test", 28, 178m, 78m, "Гипертрофия", "Europe/Moscow"),
            [], [workout], [], [], [], [], library);

        List<(string Name, List<object?[]> Rows)> sheets = XlsxExporter.BuildSheets(backup);

        List<object?[]> exSheet = sheets.Single(s => s.Name == "Упражнения").Rows;
        Assert.Equal("8–12", exSheet[1][5]);
        Assert.Equal(22.5m, exSheet[1][10]);
        Assert.Equal("8–12", exSheet[1][11]);

        List<object?[]> sessions = sheets.Single(s => s.Name == "Тренировки").Rows;
        Assert.Equal("Разгрузка", sessions[0][11]);
        Assert.Equal(true, sessions[1][11]);
        Assert.Equal(2, sessions[1][12]);
        Assert.Equal(5, sessions[1][13]);
        Assert.DoesNotContain("Целевой RIR", sessions[0]);

        List<object?[]> sets = sheets.Single(s => s.Name == "Подходы").Rows;
        Assert.DoesNotContain("RIR", sets[0]);
        Assert.Equal(sets[0].Length, sets[1].Length);

        List<object?[]> ai = sheets.Single(s => s.Name == "Контекст для ИИ").Rows;
        Assert.Contains(ai, r => Equals(r[0], "Номер мезоцикла") && Equals(r[1], 2));
        Assert.Contains(ai, r => Equals(r[0], "Неделя мезоцикла") && Equals(r[1], "3/5"));
        Assert.Contains(ai, r => Equals(r[0], "Разгрузочная неделя") && Equals(r[1], false));
        Assert.DoesNotContain(ai, r => Equals(r[0], "Целевой RIR мезоцикла"));
    }

    [Fact]
    public void CycleRowsShowCurrentSetsAndFullSchedule()
    {
        PoolExercise press = new("press", "Жим", 2, 60, RepsByStage: [10, 8], SetsByStage: [2, 4]);
        PoolExercise curl = press with { Key = "curl", Name = "Сгибание рук", SetsByStage = null };
        TrainingLibrary training = new([press, curl], [], new() { [press.Key] = new(Stage: 1) });
        SportBackup backup = new(2, DateTimeOffset.UtcNow, null, [], [], [], [], [], [], training);
        List<object?[]> rows = XlsxExporter.BuildSheets(backup).Single(s => s.Name == "Упражнения").Rows;
        int stages = Array.IndexOf(rows[0], "Подходы по ступеням");
        Assert.True(stages >= 0);
        Assert.Contains("Интервалы", rows[0]);
        Assert.Equal(4, rows[1][4]);
        Assert.Equal("2, 4", rows[1][stages]);
        Assert.Equal("2, 2", rows[2][stages]);
    }

    [Fact]
    public void MetricRowsOmitWeightsAndRepetitionsAndTextIsSafeXml()
    {
        PoolExercise timed = new("plank", "Планка", 1, Mode: TrainingProgression.DURATION, DurationSeconds: 30);
        PoolExercise distance = new("carry", "Переноска веса", 1, Mode: TrainingProgression.DISTANCE, Distance: 100);
        ProfileInput profile = new("\u0000=И\u000Bм\u001Fя💪", null, null, 45.359237m, "Сила", "UTC", Units: "lb");
        SportBackup backup = new(2, DateTimeOffset.UtcNow, profile, [], [], [], [], [], [], new([timed, distance], [], new()));
        List<(string Name, List<object?[]> Rows)> sheets = XlsxExporter.BuildSheets(backup);
        Assert.Contains(sheets[0].Rows, r => Equals(r[0], "Weight_lb") && Equals(r[1], 100m));
        Assert.All(sheets.Single(s => s.Name == "Упражнения").Rows.Skip(1), row =>
        {
            Assert.Null(row[9]);
            Assert.Null(row[10]);
            Assert.Null(row[11]);
        });
        using MemoryStream stream = new(XlsxExporter.Export(backup));
        using ZipArchive archive = new(stream, ZipArchiveMode.Read);
        using Stream sheet = archive.GetEntry("xl/worksheets/sheet1.xml")!.Open();
        Assert.Contains("'=Имя💪", System.Xml.Linq.XDocument.Load(sheet).Root!.Value);
    }
}
