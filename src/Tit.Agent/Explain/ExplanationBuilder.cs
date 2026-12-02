namespace Tit.Agent.Explain;

/// <summary>
/// Builds the "почему так?" answer for the current scenario from recorded steps only:
/// which data was received, which steps ran, what the conclusion rests on, which parts are
/// assumptions, and where data was missing or a call failed — with the effect on the answer.
/// </summary>
public static class ExplanationBuilder
{
    public static Explanation Build(IReadOnlyList<TurnTrace> scenario)
    {
        if (scenario.Count == 0)
            return Explanation.Nothing;

        var steps = new List<ExplanationStep>();
        var facts = new List<ExplanationFact>();
        var calculations = new List<string>();
        var assumptions = new List<ExplanationAssumption>();
        var gaps = new List<ExplanationGap>();
        var okSteps = new List<int>();
        ExplanationConfirmation? confirmation = null;
        Clarification? lastClarification = null;
        var number = 0;

        foreach (var turn in scenario)
        {
            foreach (var step in turn.Steps)
            {
                number++;
                steps.Add(new ExplanationStep(number, step.Action, step.Result, step.Status, step.Source) { Operation = step.Tool, CustomerResult = step.CustomerResult });
                if (step.Status is "ok" or "confirmation" && step.Facts.Count > 0)
                    okSteps.Add(number);

                AddDistinct(facts, step.Facts, f => f.Text);
                AddDistinct(calculations, step.Calculations, c => c);
                AddDistinct(assumptions, step.Assumptions, a => a.Text);
                AddDistinct(gaps, step.Gaps, g => g.What);

                if (step.Confirmation is not null)
                    confirmation = step.Confirmation;
            }

            if (turn.Clarification is { } clarification)
            {
                lastClarification = clarification;
                number++;
                steps.Add(new ExplanationStep(number,
                    "Задал уточняющий вопрос",
                    $"«{clarification.Question}»",
                    "clarification",
                    null));
                AddDistinct(gaps, [new ExplanationGap(
                    "ambiguous",
                    $"Запрос был неполным или неоднозначным: не хватало — {string.Join(", ", clarification.Missing)}.",
                    clarification.Reason,
                    "Ответьте на уточняющий вопрос — я продолжу с того же места.")], g => g.What);
            }
        }

        var request = scenario.Count == 1
            ? $"«{scenario[0].UserText}»"
            : string.Join(" → ", scenario.Select(t => $"«{t.UserText}»"));

        var lastTurn = scenario[^1];
        var conclusion = lastTurn.FinalAnswer;
        var clarificationIsOpen = lastTurn.Clarification is not null;

        return new Explanation(
            request,
            Summary(facts, calculations, gaps, confirmation, clarificationIsOpen ? lastClarification : null),
            steps,
            facts,
            calculations,
            assumptions,
            gaps,
            conclusion,
            Basis(facts, okSteps, assumptions, gaps, clarificationIsOpen),
            confirmation);
    }

    private static string Summary(
        IReadOnlyList<ExplanationFact> facts,
        IReadOnlyList<string> calculations,
        IReadOnlyList<ExplanationGap> gaps,
        ExplanationConfirmation? confirmation,
        Clarification? openClarification)
    {
        var errors = gaps.Where(g => g.Kind is "api_error" or "refused").ToArray();

        if (openClarification is not null)
            return $"Я задал уточняющий вопрос вместо ответа. Почему: {openClarification.Reason}";

        if (confirmation is not null)
        {
            return confirmation.Status switch
            {
                "PENDING" =>
                    "Я подготовил черновик платежа по данным банка и показал вам полные реквизиты. Отправка возможна только после вашего явного подтверждения — сам я платёж не отправляю.",
                "SIGNED" =>
                    "Я подготовил черновик по данным банка, показал реквизиты, и только после вашего явного подтверждения документ был подписан и передан в банк.",
                "DECLINED" => "Я подготовил черновик и запросил подтверждение; вы отказались, поэтому платёж не отправлен.",
                "EXPIRED" => "Я подготовил черновик и запросил подтверждение; ответа не было, поэтому платёж не отправлен.",
                _ => $"Я подготовил черновик и запросил подтверждение. Текущее состояние: {confirmation.Text}"
            };
        }

        if (errors.Length > 0 && facts.Count == 0)
            return $"Я не смог выполнить запрос. {errors[0].What} {errors[0].Impact}";

        var forecast = calculations.FirstOrDefault(c => c.StartsWith("Прогноз", StringComparison.Ordinal));
        if (forecast is not null)
            return $"Прогноз посчитан на сервере по данным банка: {forecast}. Это оценка, а не факт — на чём она держится и чего в ней нет, перечислено ниже.";

        if (facts.Count == 0 && gaps.Any(g => g.Kind == "no_data"))
            return $"Нужных данных в банке не нашлось. {gaps.First(g => g.Kind == "no_data").What} Поэтому я не делал вывод, а предложил изменить параметры.";

        if (facts.Count == 0)
            return "Этот ответ не потребовал данных банка: я не обращался к API и не утверждал фактов о ваших счетах и платежах.";

        var tail = errors.Length > 0 ? " Часть данных получить не удалось — это отмечено в пробелах." : "";
        return $"Ответ построен только на данных, полученных из банковского API: {Count(facts.Count, "факт", "факта", "фактов")}.{tail}";
    }

    private static string Basis(
        IReadOnlyList<ExplanationFact> facts,
        IReadOnlyList<int> okSteps,
        IReadOnlyList<ExplanationAssumption> assumptions,
        IReadOnlyList<ExplanationGap> gaps,
        bool clarificationIsOpen)
    {
        if (facts.Count == 0)
        {
            if (gaps.Any(g => g.Kind is "api_error" or "refused"))
                return "Фактов из банка нет: обращения к банку завершились ошибкой, поэтому вывод не сделан.";
            if (gaps.Any(g => g.Kind == "no_data"))
                return "Фактов нет: банк вернул пустой результат, поэтому вывод не сделан.";
            if (clarificationIsOpen)
                return "Фактов из банка пока нет: сначала нужно уточнить запрос, иначе ответ был бы догадкой.";
            return "Фактов из банка нет: ответ не опирается на банковские данные.";
        }

        var text = $"Вывод опирается на {Count(facts.Count, "факт", "факта", "фактов")} из банковского API " +
                   $"(шаги {string.Join(", ", okSteps)})";

        text += assumptions.Count == 0
            ? "; допущений нет"
            : $" и {Count(assumptions.Count, "допущение", "допущения", "допущений")} — они перечислены отдельно и не выдаются за факты";

        var limiting = gaps.Count(g => g.Kind != "ambiguous");
        if (limiting > 0)
            text += $"; {Count(limiting, "ограничение", "ограничения", "ограничений")} может повлиять на точность";

        return text + ".";
    }

    private static void AddDistinct<T>(List<T> target, IEnumerable<T> items, Func<T, string> key)
    {
        foreach (var item in items)
        {
            if (!target.Any(existing => key(existing) == key(item)))
                target.Add(item);
        }
    }

    private static string Count(int n, string one, string few, string many)
    {
        var mod100 = n % 100;
        var mod10 = n % 10;
        var word = mod100 is >= 11 and <= 14 ? many
            : mod10 == 1 ? one
            : mod10 is >= 2 and <= 4 ? few
            : many;
        return $"{n} {word}";
    }
}
