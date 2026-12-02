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
            new() { new(Guid.NewGuid(), prog.Workouts[0].Exercises[0].Id, 40m, 10, 2, false, false, false) }, 1);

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
        Assert.NotNull(zip.GetEntry("xl/worksheets/sheet9.xml"));
    }
}
