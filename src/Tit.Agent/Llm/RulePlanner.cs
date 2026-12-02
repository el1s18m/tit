using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Tit.Agent.Llm;

/// <summary>
/// Deterministic fallback when no local model is available. It never invents money facts:
/// it asks for the tool-backed details instead of guessing. The only tool it calls on its own
/// is the read-only forecast, and only for an account number the user typed.
/// </summary>
public sealed partial class RulePlanner : IChatModel
{
    public Task<ChatResponse> CompleteAsync(ChatRequest request, CancellationToken ct)
    {
        var last = request.Messages.LastOrDefault();
        if (last is { Role: "tool", Name: "reports.forecast" })
            return Task.FromResult(new ChatResponse(ForecastReply(last.Content), null));

        var lastUser = request.Messages.LastOrDefault(m => m.Role == "user")?.Content ?? string.Empty;
        var lower = lastUser.ToLowerInvariant();

        if (ForecastIntent().IsMatch(lower))
        {
            var account = Iban().Match(lastUser.ToUpperInvariant());
            if (!account.Success || !request.Tools.Any(t => t.Name == "reports.forecast"))
            {
                return Task.FromResult(new ChatResponse(
                    "По какому счёту построить прогноз? Назовите номер счёта (BY…), и я посчитаю, хватит ли денег до конца месяца.", null));
            }

            var args = new JsonObject { ["account"] = account.Value };
            if (Horizon().Match(lower) is { Success: true } h && int.TryParse(h.Groups["n"].Value, out var n) && n > 0)
            {
                if (h.Groups["unit"].Value.StartsWith("д", StringComparison.Ordinal))
                    args["days"] = Math.Min(n, 366);
                else
                    args["months"] = Math.Min(n, 12);
            }

            return Task.FromResult(new ChatResponse(null,
                [new ToolCall(Guid.NewGuid().ToString("N"), "reports.forecast",
                    System.Text.Json.JsonDocument.Parse(args.ToJsonString()).RootElement.Clone())]));
        }

        if (lower.Contains("баланс"))
        {
            return Task.FromResult(new ChatResponse(
                "Уточните счёт, по которому нужен баланс, — назовите IBAN или валюту счёта.", null));
        }

        if (lower.Contains("переведи") || lower.Contains("перевод") || lower.Contains("оплат"))
        {
            return Task.FromResult(new ChatResponse(
                "Я не исполняю платежи. Могу подготовить черновик: назовите получателя, сумму, счёт и назначение.", null));
        }

        return Task.FromResult(new ChatResponse(
            "Я помогу с операциями, балансом, черновиком платежа и прогнозом. Сформулируйте запрос.", null));
    }

    /// <summary>Repeats the server's verdict word for word: the planner adds no numbers of its own.</summary>
    private static string ForecastReply(string wrapped)
    {
        var start = wrapped.IndexOf('{');
        var end = wrapped.LastIndexOf('}');
        if (start < 0 || end <= start)
            return "Не удалось прочитать результат прогноза.";

        try
        {
            var result = JsonNode.Parse(wrapped[start..(end + 1)]);
            var ok = (result?["Ok"] ?? result?["ok"])?.GetValue<bool>() ?? false;
            var data = result?["Data"] ?? result?["data"];
            if (!ok || data?["verdict"]?.GetValue<string>() is not { } verdict)
                return "Прогноз построить не удалось — причина показана выше.";

            return $"{verdict} Это оценка, а не факт: формулы, допущения и чего не хватает в данных — по вопросу «почему?».";
        }
        catch (System.Text.Json.JsonException)
        {
            return "Не удалось прочитать результат прогноза.";
        }
    }

    [GeneratedRegex(@"(хватит|хватает|прогноз|останется|остаток на конец|до конца месяца)")]
    private static partial Regex ForecastIntent();

    [GeneratedRegex(@"\bBY\d{2}[A-Z0-9]{24}\b")]
    private static partial Regex Iban();

    [GeneratedRegex(@"на\s+(?<n>\d{1,3})\s*(?<unit>мес|дн|ден)")]
    private static partial Regex Horizon();
}
