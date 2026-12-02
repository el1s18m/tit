using System.Text;

namespace Tit.Agent.Explain;

/// <summary>One step of the scenario as the user should see it: what I did and what came back.</summary>
/// <param name="Status">ok | empty | error | clarification | confirmation | refused</param>
public sealed record ExplanationStep(int Number, string Action, string Result, string Status, string? Source)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public string? Operation { get; init; }

    [System.Text.Json.Serialization.JsonIgnore]
    public string? CustomerResult { get; init; }
}

/// <summary>A fact taken from the bank API, with the call it came from.</summary>
public sealed record ExplanationFact(string Text, string Source);

/// <summary>Something the agent did not get from the bank but relied on.</summary>
public sealed record ExplanationAssumption(string Text, bool Fragile, string? Warning);

/// <summary>
/// What is missing or went wrong, and how it changes the conclusion.
/// </summary>
/// <param name="Kind">no_data | api_error | ambiguous | incomplete | refused | limit</param>
public sealed record ExplanationGap(string Kind, string What, string Impact, string? Suggestion);

/// <summary>Where the money operation stands and the audit record that proves it.</summary>
/// <param name="Status">PENDING | SIGNED | DECLINED | EXPIRED | CANCELLED | FAILED | UNKNOWN</param>
public sealed record ExplanationConfirmation(string Status, string Text, string? AuditRef);

/// <summary>
/// The answer to "почему ты так решил?". Built only from what was recorded during the
/// scenario, so it cannot contradict what the agent showed: facts come from tool results,
/// assumptions and gaps are listed separately, and the conclusion is the agent's own reply.
/// </summary>
public sealed record Explanation(
    string Request,
    string Summary,
    IReadOnlyList<ExplanationStep> Steps,
    IReadOnlyList<ExplanationFact> Facts,
    IReadOnlyList<string> Calculations,
    IReadOnlyList<ExplanationAssumption> Assumptions,
    IReadOnlyList<ExplanationGap> Gaps,
    string? Conclusion,
    string Basis,
    ExplanationConfirmation? Confirmation)
{
    public static Explanation Nothing { get; } = new(
        "—",
        "В этой сессии ещё не было действий, которые можно объяснить. Задайте вопрос — после ответа я покажу, на каких данных он основан.",
        [], [], [], [], [], null,
        "Фактов нет: агент ещё не обращался к банку.",
        null);

    /// <summary>Plain-text form: goes into the dialog history and is readable without the UI card.</summary>
    public string ToText()
    {
        var b = new StringBuilder();
        b.AppendLine($"Запрос: {Request}");
        b.AppendLine(Summary);

        if (Steps.Count > 0)
        {
            b.AppendLine("Что я сделал:");
            foreach (var s in Steps)
                b.AppendLine($"{s.Number}. {s.Action} → {s.Result}");
        }

        if (Facts.Count > 0)
        {
            b.AppendLine("Факты из банка:");
            foreach (var f in Facts)
                b.AppendLine($"- {f.Text} [{f.Source}]");
        }

        if (Calculations.Count > 0)
        {
            b.AppendLine("Расчёты:");
            foreach (var c in Calculations)
                b.AppendLine($"- {c}");
        }

        if (Assumptions.Count > 0)
        {
            b.AppendLine("Допущения (не факты):");
            foreach (var a in Assumptions)
                b.AppendLine($"- {a.Text}{(a.Fragile && a.Warning is not null ? " ⚠ " + a.Warning : "")}");
        }

        if (Gaps.Count > 0)
        {
            b.AppendLine("Пробелы и ограничения:");
            foreach (var g in Gaps)
                b.AppendLine($"- {g.What} Влияние: {g.Impact}{(g.Suggestion is null ? "" : " Что можно сделать: " + g.Suggestion)}");
        }

        if (Confirmation is not null)
            b.AppendLine($"Подтверждение: {Confirmation.Text}");

        if (Conclusion is not null)
            b.AppendLine($"Мой ответ: {Conclusion}");

        b.Append($"Основание: {Basis}");
        return b.ToString();
    }
}
