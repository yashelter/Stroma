using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Stroma.Core;

public static class XlsxExporter
{
    private static readonly XNamespace MainNs = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace RelNs = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace PkgRelNs = "http://schemas.openxmlformats.org/package/2006/relationships";

    public static byte[] Export(SportBackup data)
    {
        List<(string Name, List<object?[]> Rows)> sheets = BuildSheets(data);
        using MemoryStream ms = new();
        using (ZipArchive zip = new(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            WriteXml(zip, "[Content_Types].xml", BuildContentTypes(sheets.Count));
            WriteXml(zip, "_rels/.rels", BuildRootRels());
            WriteXml(zip, "xl/workbook.xml", BuildWorkbook(sheets));
            WriteXml(zip, "xl/_rels/workbook.xml.rels", BuildWorkbookRels(sheets.Count));
            WriteXml(zip, "xl/styles.xml", BuildStyles());
            for (int i = 0; i < sheets.Count; i++)
            {
                WriteXml(zip, $"xl/worksheets/sheet{i + 1}.xml", BuildWorksheet(sheets[i].Rows));
            }
        }
        return ms.ToArray();
    }

    public static List<(string Name, List<object?[]> Rows)> BuildSheets(SportBackup data)
    {
        List<(string Name, List<object?[]> Rows)> sheets = new();

        string volumeUnit = data.Profile?.Units ?? "kg";
        string weightField = $"Weight_{volumeUnit}";
        string volumeField = volumeUnit == "lb" ? "Рабочий объём, фунт." : "Рабочий объём, кг";
        List<object?[]> profileRows = new()
        {
            new object?[] { "Поле", "Значение" }
        };
        if (data.Profile != null)
        {
            ProfileInput p = data.Profile;
            profileRows.Add(["Имя", p.Name]);
            profileRows.Add(["Цель", p.Goal]);
            profileRows.Add(["Возраст", p.Age]);
            profileRows.Add(["Рост, см", p.Height]);
            profileRows.Add([weightField, ProgressAnalytics.ConvertMass(p.Weight, "kg", volumeUnit)]);
            profileRows.Add(["Талия, см", p.Waist]);
            profileRows.Add(["Опыт", p.Experience]);
            profileRows.Add(["Длительность перерыва", p.BreakDuration]);
            profileRows.Add(["Тренировок в неделю", p.WorkoutsPerWeek]);
            profileRows.Add(["Оборудование", p.Equipment]);
            profileRows.Add(["Ограничения", p.Limitations]);
            profileRows.Add(["Единицы веса", p.Units]);
            profileRows.Add(["Неделя адаптации", p.AdaptationWeek]);
            profileRows.Add(["Цель, ккал", p.TargetCalories]);
            profileRows.Add(["Цель по белку, г", p.TargetProtein]);
        }
        sheets.Add(("Профиль", profileRows));

        List<object?[]> programRows = new()
        {
            new object?[] { "ID программы", "Программа", "Версия", "Длина цикла", "Текущий цикл", "День", "ID упражнения", "Упражнение", "Ключ упражнения", "Общий вес", "Вес одной гантели", "Подходы", "Минимум повторений", "Максимум повторений", "Вес", "Шаг веса", "Отдых, с", "Режим прогрессии", "Чередовать с" }
        };
        foreach (ProgramDocument prog in data.Programs)
        {
            foreach (WorkoutPlan day in prog.Workouts)
            {
                foreach (ExercisePlan ex in day.Exercises)
                {
                    programRows.Add([prog.Id.ToString(), prog.Name, prog.Version, prog.CycleLength, prog.CurrentCycleNumber, day.Name, ex.Id.ToString(), ex.Name, ex.CanonicalKey ?? "", ex.UseSharedWeight, ex.PerDumbbell, ex.Sets, ex.MinReps, ex.MaxReps, ex.Weight, ex.Step, ex.RestSeconds, ex.ProgressionMode, ex.AlternateWithName ?? ""]);
                }
            }
        }
        if (data.Training is { } training)
        {
            List<object?[]> exerciseRows = new()
            {
                new object?[] { "Ключ", "Упражнение", "Режим", "Единица нагрузки", "Подходы", "Повторы по ступеням", "Шаг веса", "Цикл", "Ступень", "Начальный вес цикла", "Целевой вес", "Целевые повторы", "Целевое время, с", "Целевая дистанция, м" }
            };
            foreach (PoolExercise exercise in training.Exercises)
            {
                ExerciseProgress progress = training.ProgressFor(exercise.Key);
                ExercisePlan plan = TrainingProgression.Resolve(exercise, progress);
                bool isDouble = exercise.Mode == TrainingProgression.DOUBLE;
                string stageOrRange = isDouble ? $"{plan.MinReps}–{plan.MaxReps}" : string.Join(", ", exercise.RepsByStage ?? []);
                bool metric = exercise.Mode is TrainingProgression.DURATION or TrainingProgression.DISTANCE;
                object? targetReps = metric ? null : isDouble ? $"{plan.MinReps}–{plan.MaxReps}" : plan.MinReps;
                decimal? cycleStart = metric || isDouble ? null : (progress.CycleStart ?? exercise.StartWeight);
                exerciseRows.Add([exercise.Key, exercise.Name, exercise.Mode, exercise.LoadUnit, plan.Sets,
                    metric ? null : stageOrRange, metric ? null : exercise.Step, plan.ExerciseCycle, plan.ExerciseStage,
                    cycleStart, metric ? null : plan.Weight, targetReps, plan.TargetDurationSeconds, plan.TargetDistance]);
            }
            List<object?[]> templateRows = new()
            {
                new object?[] { "ID шаблона", "Шаблон", "Порядок", "Ключ упражнения", "Заметка" }
            };
            foreach (WorkoutTemplate workout in training.Workouts)
            {
                for (int i = 0; i < workout.ExerciseKeys.Count; i++)
                {
                    templateRows.Add([workout.Id.ToString(), workout.Name, i + 1, workout.ExerciseKeys[i], workout.Notes]);
                }
            }
            sheets.Add(("Упражнения", exerciseRows));
            sheets.Add(("Шаблоны", templateRows));
        }
        else
        {
            sheets.Add(("Программа", programRows));
        }

        List<object?[]> sessionRows = new()
        {
            new object?[] { "ID тренировки", "ID программы", "Версия программы", "Цикл прежней программы", "Шаблон", "Начало", "Завершение", "Длительность, мин", "Рабочие подходы", volumeField, "Заметки", "Разгрузка", "Номер мезоцикла", "Неделя мезоцикла", "Целевой RIR" }
        };
        foreach (WorkoutDocument w in data.Workouts.OrderByDescending(x => x.StartedAt))
        {
            int mins = w.CompletedAt.HasValue ? Math.Max(0, (int)(w.CompletedAt.Value - w.StartedAt).TotalMinutes) : 0;
            int workingCount = w.Sets.Count(s => !s.Warmup);
            decimal volume = ProgressAnalytics.WorkingVolume(w, data.Profile?.Units ?? "kg");
            sessionRows.Add([w.Id.ToString(), w.ProgramId == Guid.Empty ? null : w.ProgramId.ToString(),
                w.ProgramId == Guid.Empty ? null : w.ProgramVersion, w.ProgramId == Guid.Empty ? null : w.CycleNumber,
                w.Plan.Name, w.StartedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm"), w.CompletedAt?.ToLocalTime().ToString("yyyy-MM-dd HH:mm") ?? "", mins, workingCount, volume, w.Notes ?? "",
                w.IsDeload, w.MesocycleNumber, w.MesocycleWeek, w.TargetRir]);
        }
        sheets.Add(("Тренировки", sessionRows));

        List<object?[]> setRows = new()
        {
            new object?[] { "ID подхода", "ID тренировки", "Дата", "ID упражнения", "Упражнение", "Вес", "Повторения", "Разминка", "Боль", "Ошибка техники", "Длительность, с", "Дистанция, м", "Ключ упражнения", "Единица нагрузки", "Цикл упражнения", "Ступень упражнения", "RIR" }
        };
        foreach (WorkoutDocument w in data.Workouts.OrderByDescending(x => x.StartedAt))
        {
            foreach (SetInput s in w.Sets)
            {
                ExercisePlan? plan = w.Plan.Exercises.Find(e => e.Id == s.ExerciseId);
                string key = plan != null ? TrainingMigration.HistoryKey(w, plan, data.Training?.LegacyKeys) : "";
                string? unit = plan?.ProgressRevision.HasValue == true ? plan.LoadUnit : data.Profile?.Units;
                setRows.Add([s.Id.ToString(), w.Id.ToString(), w.StartedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm"),
                    s.ExerciseId.ToString(), plan?.Name ?? "Неизвестно", s.Weight, s.Reps, s.Warmup, s.Pain, s.TechniqueIssue,
                    s.DurationSeconds, s.Distance, key, unit, plan?.ExerciseCycle, plan?.ExerciseStage, s.Rir]);
            }
        }
        sheets.Add(("Подходы", setRows));

        List<object?[]> cardioRows = new()
        {
            new object?[] { "Id", "Дата", "Тип", "Минуты", "Дистанция, м", "Темп, мин на 100 м", "Стиль", "Интервалы", "Интенсивность RPE", "Комментарий" }
        };
        foreach (CardioInput c in data.Cardio.OrderByDescending(x => x.At))
        {
            decimal? pace = string.Equals(c.Type, "Плавание", StringComparison.OrdinalIgnoreCase) ? ProgressAnalytics.SwimmingPacePer100m(c.Minutes, c.Distance) : null;
            cardioRows.Add([c.Id.ToString(), c.At.ToLocalTime().ToString("yyyy-MM-dd HH:mm"), c.Type, c.Minutes, c.Distance, pace, c.Style ?? "", c.Intervals, c.PerceivedIntensity, c.Comment ?? ""]);
        }
        sheets.Add(("Кардио", cardioRows));

        List<object?[]> measRows = new()
        {
            new object?[] { "Id", "Дата", weightField, "Талия, см", "Грудь, см", "Плечи, см", "Руки, см", "Бедро, см", "WHtR" }
        };
        foreach (MeasurementInput m in data.Measurements.OrderByDescending(x => x.At))
        {
            decimal? whtr = ProgressAnalytics.WaistToHeightRatio(m.Waist, data.Profile?.Height);
            measRows.Add([m.Id.ToString(), m.At.ToLocalTime().ToString("yyyy-MM-dd"), ProgressAnalytics.ConvertMass(m.Weight, "kg", volumeUnit), m.Waist, m.Chest, m.Shoulders, m.Arms, m.Thigh, whtr]);
        }
        sheets.Add(("Замеры", measRows));

        List<object?[]> nutRows = new()
        {
            new object?[] { "Id", "Дата", "Калории, ккал", "Белки, г", "Жиры, г", "Углеводы, г", "Сон, ч", "Усталость от 0 до 10", "Самочувствие" }
        };
        foreach (NutritionInput n in data.Nutrition.OrderByDescending(x => x.At))
        {
            nutRows.Add([n.Id.ToString(), n.At.ToLocalTime().ToString("yyyy-MM-dd"), n.Calories, n.Protein, n.Fat, n.Carbohydrates, n.SleepHours, n.Fatigue, n.Wellbeing ?? ""]);
        }
        sheets.Add(("Питание", nutRows));

        List<object?[]> progressRows = new()
        {
            new object?[] { "Показатель", "Значение" }
        };
        progressRows.Add(["Завершённые тренировки", data.Workouts.Count(w => w.CompletedAt.HasValue)]);
        progressRows.Add(["Всего рабочих подходов", data.Workouts.SelectMany(w => w.Sets).Count(s => !s.Warmup)]);
        progressRows.Add([volumeField, data.Workouts.Sum(w => ProgressAnalytics.WorkingVolume(w, volumeUnit))]);
        progressRows.Add(["Всего кардио, мин", data.Cardio.Sum(c => c.Minutes)]);
        sheets.Add(("Прогресс", progressRows));

        List<object?[]> aiRows = new()
        {
            new object?[] { "Ключ", "Значение" },
            new object?[] { "Дата экспорта", data.ExportedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm") },
            new object?[] { "Цель", data.Profile?.Goal ?? "не указана" },
            new object?[] { "Неделя адаптации", data.Profile?.AdaptationWeek?.ToString() ?? "выключена" },
        };
        if (data.Training?.Mesocycle is { } meso)
        {
            aiRows.Add(["Номер мезоцикла", meso.Number]);
            aiRows.Add(["Неделя мезоцикла", meso.IsDeloadWeek ? $"разгрузка (после {meso.WorkingWeeks} нед.)" : $"{meso.CurrentWeek}/{meso.WorkingWeeks}"]);
            aiRows.Add(["Разгрузочная неделя", meso.IsDeloadWeek]);
            aiRows.Add(["Целевой RIR мезоцикла", MesocycleEngine.TargetRir(meso)]);
        }
        else
        {
            aiRows.Add(["Мезоцикл", "не настроен"]);
        }
        aiRows.Add(["Примечание", "Вес гантели указан за одну, в объёме учтены обе. Отсутствующие значения оставлены пустыми и не являются нулями. Не ставь медицинский диагноз."]);
        sheets.Add(("Контекст для ИИ", aiRows));

        return sheets;
    }

    private static void WriteXml(ZipArchive zip, string path, XDocument doc)
    {
        ZipArchiveEntry entry = zip.CreateEntry(path, CompressionLevel.Optimal);
        using Stream stream = entry.Open();
        using StreamWriter writer = new(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        doc.Save(writer, SaveOptions.DisableFormatting);
    }

    private static XDocument BuildContentTypes(int sheetCount)
    {
        XNamespace ns = "http://schemas.openxmlformats.org/package/2006/content-types";
        XElement types = new(ns + "Types",
            new XElement(ns + "Default", new XAttribute("Extension", "rels"), new XAttribute("ContentType", "application/vnd.openxmlformats-package.relationships+xml")),
            new XElement(ns + "Default", new XAttribute("Extension", "xml"), new XAttribute("ContentType", "application/xml")),
            new XElement(ns + "Override", new XAttribute("PartName", "/xl/workbook.xml"), new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml")),
            new XElement(ns + "Override", new XAttribute("PartName", "/xl/styles.xml"), new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml"))
        );
        for (int i = 1; i <= sheetCount; i++)
        {
            types.Add(new XElement(ns + "Override",
                new XAttribute("PartName", $"/xl/worksheets/sheet{i}.xml"),
                new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml")));
        }
        return new XDocument(new XDeclaration("1.0", "utf-8", null), types);
    }

    private static XDocument BuildRootRels() =>
        new(new XDeclaration("1.0", "utf-8", null),
            new XElement(PkgRelNs + "Relationships",
                new XElement(PkgRelNs + "Relationship",
                    new XAttribute("Id", "rId1"),
                    new XAttribute("Тип", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument"),
                    new XAttribute("Target", "xl/workbook.xml"))));

    private static XDocument BuildWorkbook(List<(string Name, List<object?[]> Rows)> sheets)
    {
        XElement sheetsEl = new(MainNs + "sheets");
        for (int i = 0; i < sheets.Count; i++)
        {
            sheetsEl.Add(new XElement(MainNs + "sheet",
                new XAttribute("name", sheets[i].Name),
                new XAttribute("sheetId", i + 1),
                new XAttribute(RelNs + "id", $"rId{i + 1}")));
        }
        return new XDocument(new XDeclaration("1.0", "utf-8", null),
            new XElement(MainNs + "workbook",
                new XAttribute(XNamespace.Xmlns + "r", RelNs.NamespaceName),
                sheetsEl));
    }

    private static XDocument BuildWorkbookRels(int sheetCount)
    {
        XElement rels = new(PkgRelNs + "Relationships");
        for (int i = 1; i <= sheetCount; i++)
        {
            rels.Add(new XElement(PkgRelNs + "Relationship",
                new XAttribute("Id", $"rId{i}"),
                new XAttribute("Тип", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet"),
                new XAttribute("Target", $"worksheets/sheet{i}.xml")));
        }
        rels.Add(new XElement(PkgRelNs + "Relationship",
            new XAttribute("Id", $"rId{sheetCount + 1}"),
            new XAttribute("Тип", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles"),
            new XAttribute("Target", "styles.xml")));
        return new XDocument(new XDeclaration("1.0", "utf-8", null), rels);
    }

    private static XDocument BuildStyles() =>
        new(new XDeclaration("1.0", "utf-8", null),
            new XElement(MainNs + "styleSheet",
                new XElement(MainNs + "fonts", new XAttribute("count", 2),
                    new XElement(MainNs + "font", new XElement(MainNs + "sz", new XAttribute("val", 11)), new XElement(MainNs + "name", new XAttribute("val", "Calibri"))),
                    new XElement(MainNs + "font", new XElement(MainNs + "b"), new XElement(MainNs + "sz", new XAttribute("val", 11)), new XElement(MainNs + "name", new XAttribute("val", "Calibri")))),
                new XElement(MainNs + "fills", new XAttribute("count", 1),
                    new XElement(MainNs + "fill", new XElement(MainNs + "patternFill", new XAttribute("patternType", "none")))),
                new XElement(MainNs + "borders", new XAttribute("count", 1),
                    new XElement(MainNs + "border")),
                new XElement(MainNs + "cellXfs", new XAttribute("count", 2),
                    new XElement(MainNs + "xf", new XAttribute("fontId", 0), new XAttribute("fillId", 0), new XAttribute("borderId", 0)),
                    new XElement(MainNs + "xf", new XAttribute("fontId", 1), new XAttribute("fillId", 0), new XAttribute("borderId", 0), new XAttribute("applyFont", 1)))));

    private static XDocument BuildWorksheet(List<object?[]> rows)
    {
        XElement sheetData = new(MainNs + "sheetData");
        for (int r = 0; r < rows.Count; r++)
        {
            XElement rowEl = new(MainNs + "row", new XAttribute("r", r + 1));
            object?[] cells = rows[r];
            for (int c = 0; c < cells.Length; c++)
            {
                object? val = cells[c];
                if (val == null) { continue; }
                string cellRef = ColumnName(c) + (r + 1);
                int style = r == 0 ? 1 : 0;

                if (val is bool b)
                {
                    rowEl.Add(new XElement(MainNs + "c",
                        new XAttribute("r", cellRef),
                        new XAttribute("t", "b"),
                        new XAttribute("s", style),
                        new XElement(MainNs + "v", b ? "1" : "0")));
                }
                else if (val is int or long or decimal or double or float)
                {
                    string num = Convert.ToString(val, CultureInfo.InvariantCulture) ?? "0";
                    rowEl.Add(new XElement(MainNs + "c",
                        new XAttribute("r", cellRef),
                        new XAttribute("s", style),
                        new XElement(MainNs + "v", num)));
                }
                else
                {
                    string text = SanitizeText(val.ToString() ?? "");
                    rowEl.Add(new XElement(MainNs + "c",
                        new XAttribute("r", cellRef),
                        new XAttribute("t", "inlineStr"),
                        new XAttribute("s", style),
                        new XElement(MainNs + "is", new XElement(MainNs + "t", text))));
                }
            }
            sheetData.Add(rowEl);
        }
        return new XDocument(new XDeclaration("1.0", "utf-8", null),
            new XElement(MainNs + "worksheet", sheetData));
    }

    private static string SanitizeText(string text)
    {
        StringBuilder clean = new(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            if (XmlConvert.IsXmlChar(text[i]))
            {
                clean.Append(text[i]);
            }
            else if (char.IsSurrogatePair(text, i))
            {
                clean.Append(text, i, 2);
                i++;
            }
        }
        text = clean.ToString();
        if (text.Length > 0 && (text[0] == '=' || text[0] == '+' || text[0] == '-' || text[0] == '@'))
        {
            return "'" + text;
        }
        return text;
    }

    private static string ColumnName(int index)
    {
        StringBuilder sb = new();
        int n = index;
        while (n >= 0)
        {
            sb.Insert(0, (char)('A' + (n % 26)));
            n = (n / 26) - 1;
        }
        return sb.ToString();
    }
}
