namespace Stroma.Core;

public enum AnalysisKind
{
    LatestWorkout,
    ExerciseProgress,
    TrainingWeek,
    TrainingCycle,
    Hypertrophy,
    Recovery,
    Nutrition,
    Period,
    Custom
}

public static class AiPromptBuilder
{
    public static string BuildPrompt(
        AnalysisKind kind,
        ProfileInput? profile,
        WorkoutDocument? latestWorkout = null,
        string? exerciseName = null,
        string? customQuestion = null,
        MesocycleState? mesocycle = null)
    {
        string goal = string.IsNullOrWhiteSpace(profile?.Goal) ? "гипертрофия и атлетичное телосложение" : profile!.Goal;
        string adaptation = profile?.AdaptationWeek.HasValue == true
            ? $"неделя адаптации {profile.AdaptationWeek}"
            : "основная фаза (адаптация завершена)";
        string mesocycleLine = mesocycle != null && profile?.AdaptationWeek is not (>= 1 and <= 4)
            ? $"\nМезоцикл: #{mesocycle.Number}, {(mesocycle.IsDeloadWeek ? "разгрузочная неделя (deload)" : $"неделя {mesocycle.CurrentWeek} из {mesocycle.WorkingWeeks}")}, целевой RIR {MesocycleEngine.TargetRir(mesocycle)}."
            : "";

        string focus = kind switch
        {
            AnalysisKind.LatestWorkout when latestWorkout != null =>
                $"Проанализируй последнюю тренировку «{latestWorkout.Plan.Name}» от {latestWorkout.StartedAt.ToLocalTime():dd.MM.yyyy}, сравни её с предыдущими занятиями и оцени изменение рабочих весов, повторений и тренировочного объёма.",
            AnalysisKind.ExerciseProgress when !string.IsNullOrWhiteSpace(exerciseName) =>
                $"Проанализируй динамику упражнения «{exerciseName}»: рабочие веса, повторения, объём, расчётный 1ПМ и признаки плато или перетренированности.",
            AnalysisKind.TrainingWeek =>
                "Проанализируй последнюю тренировочную неделю: суммарный объём, распределение подходов по мышечным группам и восстановление.",
            AnalysisKind.TrainingCycle =>
                "Сравни завершённые циклы отдельно по каждому упражнению. Оцени, как менялись стартовый и пиковый вес, и на каких ступенях был недобор подходов или повторений. Учитывай плановое число подходов для каждой ступени.",
            AnalysisKind.Hypertrophy =>
                "Оцени программу и фактический объём с точки зрения гипертрофии: хватает ли рабочих подходов на каждую мышечную группу, подходят ли диапазоны повторений.",
            AnalysisKind.Recovery =>
                "Проанализируй восстановление: сон, усталость, самочувствие, отметки боли и проблем с техникой.",
            AnalysisKind.Nutrition =>
                "Проанализируй питание и динамику массы тела / талии: соответствует ли калорийность и потребление белка поставленной цели.",
            AnalysisKind.Period =>
                "Проанализируй долгосрочный прогресс за весь выгруженный период: регулярность, рост рабочих весов, изменение композиции тела.",
            AnalysisKind.Custom when !string.IsNullOrWhiteSpace(customQuestion) =>
                customQuestion.Trim(),
            _ =>
                "Проанализируй мои тренировки, оцени прогрессию и предложи корректировки следующей тренировки."
        };

        return
$@"Проанализируй мои результаты тренировок из прикреплённого Excel-файла Stroma (.xlsx).

Цель: {goal}.
Фаза: {adaptation}.{mesocycleLine}

Задача:
{focus}

Укажи:
1. Какие упражнения уверенно прогрессируют, а где наблюдается застой или снижение.
2. Конкретные предложения по весам, повторениям и объёму на следующую тренировку.
3. Учти замеры тела и восстановление (если данные есть на соответствующих листах).

Правила:
- Используй только реальные значения из файла.
- Отсутствующие данные не считай нулями и не выдумывай.
- Сначала уточни недостающие детали, если их не хватает.
- Не ставь медицинский диагноз.";
    }

    public static string BuildChatGptUrl(string prompt)
    {
        return "https://chatgpt.com/?q=" + Uri.EscapeDataString(prompt);
    }
}
