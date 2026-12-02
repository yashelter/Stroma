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
        string? customQuestion = null)
    {
        string goal = string.IsNullOrWhiteSpace(profile?.Goal) ? "гипертрофия и атлетичное телосложение" : profile!.Goal;
        string adaptation = profile?.AdaptationWeek.HasValue == true
            ? $"неделя адаптации {profile.AdaptationWeek}"
            : "основная фаза (адаптация завершена)";
        string cycleInfo = $"Текущий цикл: {profile?.CycleNumber ?? 1}.";

        string focus = kind switch
        {
            AnalysisKind.LatestWorkout when latestWorkout != null =>
                $"Проанализируй последнюю тренировку «{latestWorkout.Plan.Name}» от {latestWorkout.StartedAt.ToLocalTime():dd.MM.yyyy} (цикл {latestWorkout.CycleNumber}), сравни её с предыдущими занятиями и оцени изменение рабочих весов, повторений, тренировочного объёма и RIR.",
            AnalysisKind.ExerciseProgress when !string.IsNullOrWhiteSpace(exerciseName) =>
                $"Проанализируй динамику упражнения «{exerciseName}»: рабочие веса, повторения, объём, расчётный 1ПМ, RIR и признаки плато или перетренированности.",
            AnalysisKind.TrainingWeek =>
                "Проанализируй последнюю тренировочную неделю: суммарный объём, распределение подходов по мышечным группам, восстановление и кардио.",
            AnalysisKind.TrainingCycle =>
                "Проанализируй весь тренировочный цикл: сравни циклы между собой, оцени сбалансированность дней и сквозную прогрессию весов.",
            AnalysisKind.Hypertrophy =>
                "Оцени программу и фактический объём с точки зрения гипертрофии: хватает ли рабочих подходов на каждую мышечную группу, оптимален ли RIR и диапазоны повторений.",
            AnalysisKind.Recovery =>
                "Проанализируй восстановление: сон, усталость, самочувствие, отметки боли/техники, влияние плавания и кардио на силовую прогрессию.",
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
$@"Проанализируй мои результаты тренировок из прикреплённого Excel-файла SPORT (.xlsx).

Цель: {goal}.
Фаза: {adaptation}. {cycleInfo}

Задача:
{focus}

Укажи:
1. Какие упражнения уверенно прогрессируют, а где наблюдается застой или снижение.
2. Конкретные предложения по весам, повторениям и объёму на следующую тренировку.
3. Учти плавание/кардио, замеры тела и восстановление (если данные есть на соответствующих листах).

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
