using Stroma.Core;
using static Stroma.Core.TrainingProgression;

namespace Stroma.App.Components.Program;

public sealed class ExerciseSetup
{
    private const int DEFAULT_SETS = 3;
    private const int DEFAULT_REST = 120;
    private const int DEFAULT_MIN = 8;
    private const int DEFAULT_MAX = 12;
    private const int DEFAULT_MANUAL_REPS = 10;
    private const int DEFAULT_SECONDS = 30;
    private const int DEFAULT_SECONDS_STEP = 5;
    private const decimal DEFAULT_METERS = 100;
    private const decimal DEFAULT_METERS_STEP = 25;
    private const decimal DEFAULT_WEIGHT_STEP = 2.5m;
    private const int REP_DECREMENT = 2;
    private const string BODYWEIGHT = "bodyweight";
    private const string TIME = "time";
    private const string BODY_EQUIPMENT = "Собственный вес";
    private const string DUMBBELLS = "Гантели";
    private const string PLANK = "Планка";
    private const string BLOCK = "Блочный тренажёр";
    private static readonly int[] DefaultReps = [12, 10, 8, 6];
    private readonly PoolExercise? _original;
    private readonly string _profileUnit;

    public ExerciseSetup(PoolExercise? exercise, string profileUnit)
    {
        _original = exercise;
        _profileUnit = profileUnit;
        Name = exercise?.Name ?? "";
        Key = exercise?.Key ?? "";
        Muscles = exercise?.Muscles;
        Notes = exercise?.Notes;
        Mode = exercise?.Mode ?? CYCLE;
        Unit = exercise == null || exercise.LoadUnit == TIME ? profileUnit : exercise.LoadUnit;
        PerDumbbell = exercise?.PerDumbbell ?? false;
        StartWeight = exercise?.StartWeight;
        Step = exercise?.Step > 0 ? exercise.Step : DEFAULT_WEIGHT_STEP;
        Rest = exercise?.RestSeconds ?? DEFAULT_REST;
        Sets = exercise?.Sets ?? DEFAULT_SETS;
        MinReps = exercise?.MinReps ?? DEFAULT_MIN;
        MaxReps = exercise?.MaxReps ?? DEFAULT_MAX;
        ManualReps = exercise?.Mode == MANUAL ? exercise.RepsByStage![0] : DEFAULT_MANUAL_REPS;
        Seconds = exercise?.DurationSeconds ?? DEFAULT_SECONDS;
        SecondsStep = exercise?.DurationStep ?? DEFAULT_SECONDS_STEP;
        UseIntervals = exercise?.Intervals != null;
        ProgressTime = SecondsStep > 0;
        Intervals = exercise?.Intervals?.ToList() ?? [];
        Meters = exercise?.Distance ?? DEFAULT_METERS;
        MetersStep = exercise?.DistanceStep ?? DEFAULT_METERS_STEP;
        IndividualSets = exercise?.SetsByStage != null;
        IReadOnlyList<int> reps = exercise?.Mode == CYCLE ? exercise.RepsByStage! : DefaultReps;
        for (int i = 0; i < reps.Count; i++)
        {
            Stages.Add(new Stage(exercise?.SetsByStage?[i] ?? Sets, reps[i]));
        }
    }

    public string Name { get; set; }
    public string Key { get; set; }
    public string? Muscles { get; set; }
    public string? Notes { get; set; }
    public string Mode { get; set; }
    public string Unit { get; set; }
    public bool PerDumbbell { get; set; }
    public decimal? StartWeight { get; set; }
    public decimal Step { get; set; }
    public int Rest { get; set; }
    public int Sets { get; set; }
    public int MinReps { get; set; }
    public int MaxReps { get; set; }
    public int ManualReps { get; set; }
    public bool ProgressTime { get; set; }
    public bool UseIntervals { get; set; }
    public List<TimedInterval> Intervals { get; }
    public int Seconds { get; set; }
    public int SecondsStep { get; set; }
    public decimal Meters { get; set; }
    public decimal MetersStep { get; set; }
    public bool IndividualSets { get; private set; }
    public List<Stage> Stages { get; } = new();
    public bool IsBodyweight => Unit == BODYWEIGHT;
    public string ExerciseKey => _original?.Key ?? (string.IsNullOrWhiteSpace(Key) ? Name : Key).Trim().ToLowerInvariant();

    public sealed class Stage(int sets, int reps)
    {
        public int Sets { get; set; } = sets;
        public int Reps { get; set; } = reps;
    }

    public static string SuggestedMode(ExerciseInfo info) => info switch
    {
        { Name: PLANK } => DURATION,
        { Equipment: DUMBBELLS or BLOCK or BODY_EQUIPMENT } => DOUBLE,
        _ => CYCLE
    };

    public void UseCatalogDefaults(ExerciseInfo info)
    {
        Mode = SuggestedMode(info);
        Unit = info.Equipment == BODY_EQUIPMENT ? BODYWEIGHT : _profileUnit;
        PerDumbbell = info.Equipment == DUMBBELLS;
    }

    private bool _chosenSets;

    private int SuggestedSets(int index) => _chosenSets || _original?.SetsByStage != null
        ? Stages[index].Sets : Sets + (index * 2 >= Stages.Count ? 1 : 0);

    public string SetPreview(bool individual) => string.Join(" → ", Stages.Select((stage, index) =>
        $"{(individual ? SuggestedSets(index) : Sets)} × {stage.Reps}"));

    public void SelectSets(bool individual)
    {
        if (individual == IndividualSets)
        {
            return;
        }
        if (!individual)
        {
            Sets = Stages[0].Sets;
        }
        else
        {
            for (int i = 0; i < Stages.Count; i++)
            {
                Stages[i].Sets = SuggestedSets(i);
            }
            _chosenSets = true;
        }
        IndividualSets = individual;
    }

    public void AddStage()
    {
        Stage last = Stages[^1];
        Stages.Add(new Stage(last.Sets, Math.Max(1, last.Reps - REP_DECREMENT)));
    }

    public decimal StageWeight(int index) => (StartWeight ?? 0) + index * Step;

    public string? VolumeError()
    {
        if (Rest < 0)
        {
            return "Отдых не может быть отрицательным. Укажите 0, чтобы отключить таймер.";
        }
        if (Mode != CYCLE && Sets < 1)
        {
            return "Нужен хотя бы один рабочий подход.";
        }
        return null;
    }

    public string? LoadError()
    {
        if (Mode == DURATION)
        {
            if (UseIntervals)
            {
                return TimedInterval.Valid(Intervals) ? null : "Укажите названия, время и хотя бы один рабочий интервал. Весь подход с прибавкой — до 24 часов.";
            }
            return Seconds > 0 && (!ProgressTime || SecondsStep >= 0) ? null : "Укажите время больше нуля и прибавку от нуля.";
        }
        if (Mode == DISTANCE)
        {
            return Meters > 0 && MetersStep > 0 ? null : "Дистанция и шаг должны быть больше нуля.";
        }
        if (StartWeight < 0 || (!IsBodyweight && Mode != MANUAL && StartWeight is null or 0))
        {
            return "Введите рабочий вес. Для упражнения без отягощения выберите «Свой вес».";
        }
        if (Mode != MANUAL && Step <= 0)
        {
            return "Шаг веса должен быть больше нуля.";
        }
        if (Mode == DOUBLE && (MinReps < 1 || MaxReps < MinReps))
        {
            return "Минимум — от одного повтора. Максимум не может быть меньше минимума.";
        }
        if (Mode == MANUAL && ManualReps < 1)
        {
            return "Укажите хотя бы один повтор.";
        }
        return null;
    }

    public string? StagesError()
    {
        if (IndividualSets ? Stages.Any(s => s.Sets < 1) : Sets < 1)
        {
            return "На каждой ступени нужен хотя бы один подход.";
        }
        for (int i = 0; i < Stages.Count; i++)
        {
            if (Stages[i].Reps < 1)
            {
                return $"Ступень {i + 1} — укажите хотя бы один повтор.";
            }
            if (i > 0 && Stages[i].Reps > Stages[i - 1].Reps)
            {
                return $"Ступень {i + 1} — оставьте до {Stages[i - 1].Reps} повторов. С ростом веса повторы не увеличиваются.";
            }
        }
        return null;
    }

    public PoolExercise Build()
    {
        List<TimedInterval>? blocks = Mode == DURATION && UseIntervals
            ? Intervals.Select(b => ProgressTime ? b : b with { Step = 0 }).ToList() : null;
        int durationStep = Mode == DURATION && !ProgressTime ? 0 : blocks?.Sum(b => b.Step) ?? SecondsStep;
        bool strength = Mode is CYCLE or DOUBLE or MANUAL;
        bool individual = Mode == CYCLE && IndividualSets;
        return new PoolExercise(ExerciseKey, Name.Trim(), individual ? Stages[0].Sets : Sets,
            strength ? StartWeight ?? 0 : 0, strength ? Step : 1,
            Mode switch
            {
                CYCLE => Stages.Select(s => s.Reps).ToList(),
                MANUAL => [ManualReps],
                _ => null
            },
            Rest, Mode == DURATION ? TIME : Unit, Mode,
            Mode == DURATION ? blocks == null ? Seconds : TimedInterval.Work(blocks) : null, durationStep,
            Mode == DISTANCE ? Meters : null, MetersStep,
            strength && !IsBodyweight && PerDumbbell, Notes?.Trim(),
            Mode == DOUBLE ? MinReps : null, Mode == DOUBLE ? MaxReps : null,
            string.IsNullOrWhiteSpace(Muscles) ? null : Muscles.Trim(),
            individual ? Stages.Select(s => s.Sets).ToList() : null, blocks);
    }
}
