namespace Tit.Agent.Llm;

/// <summary>
/// Deterministic fallback when no local model is available. It never invents money facts:
/// it asks for the tool-backed details instead of guessing.
/// </summary>
public sealed class RulePlanner : IChatModel
{
    public Task<ChatResponse> CompleteAsync(ChatRequest request, CancellationToken ct)
    {
        var lastUser = request.Messages.LastOrDefault(m => m.Role == "user")?.Content ?? string.Empty;
        var lower = lastUser.ToLowerInvariant();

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
}
