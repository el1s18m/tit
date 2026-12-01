namespace Tit.Agent.Explain;

public sealed record Explanation(
    IReadOnlyList<string> Facts,
    IReadOnlyList<string> Assumptions,
    string? Math,
    IReadOnlyList<string> Gaps);

/// <summary>
/// Builds the "почему так?" answer from the trace: facts from successful calls,
/// assumptions from forecast/finance tools, gaps from denials and bank errors.
/// </summary>
public static class ExplanationBuilder
{
    public static Explanation Build(Trace trace)
    {
        var facts = new List<string>();
        var assumptions = new List<string>();
        var gaps = new List<string>();
        string? math = null;

        foreach (var e in trace.Events)
        {
            switch (e.Action)
            {
                case TraceAction.ToolCallAllowed:
                    facts.Add(e.Detail is null
                        ? $"Инструмент {e.Tool} выполнен успешно."
                        : $"Инструмент {e.Tool}: {e.Detail}");
                    if (e.Tool is "reports.forecast")
                        assumptions.Add("Прогноз линейный, история — последние месяцы; разовые платежи не исключены.");
                    if (e.Tool is "finance.calculate")
                        math = e.Detail ?? "Арифметика выполнена через finance.calculate.";
                    break;

                case TraceAction.ToolCallDenied:
                    gaps.Add($"Вызов {e.Tool} отклонён: {e.Detail ?? "недоступен"}.");
                    break;

                case TraceAction.ConfirmationIssued:
                    facts.Add("Подготовлен черновик и запрошено подтверждение человека.");
                    break;

                case TraceAction.Signed:
                    facts.Add("Платёж подписан человеком в канале подтверждения.");
                    break;
            }
        }

        foreach (var error in trace.Errors)
        {
            if (!gaps.Contains(error))
                gaps.Add(error);
        }

        if (facts.Count == 0)
            facts.Add("Фактов из инструментов нет: ответ построен без банковских данных.");

        if (gaps.Count == 0)
            gaps.Add("Ограничения: данные ограничены доступными инструментами и текущим шагом сессии.");

        return new Explanation(facts, assumptions, math, gaps);
    }
}
