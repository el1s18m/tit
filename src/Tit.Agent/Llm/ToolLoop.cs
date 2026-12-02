using System.Text.Json;
using System.Text.Json.Nodes;
using Tit.Agent.Llm;
using Tit.Agent.Prompt;
using Tit.Agent.Sessions;
using Tit.Agent.Tools;
using Tit.ToolContracts;

namespace Tit.Agent.Llm;

public sealed record ChoiceItem(string Id, string Title, string? Subtitle = null);

public sealed record ConfirmBlock(
    string TokenId,
    DateTimeOffset ExpiresAt,
    DocumentView Document,
    bool RequiresExplicit = true);

/// <summary>
/// A UI block. Fields are explicit instead of one untyped <c>data</c> bag, so the
/// frontend can render text, choices, drafts, confirmations and errors without guessing.
/// </summary>
public sealed record TurnBlock(
    string Type,
    string? Text = null,
    IReadOnlyList<ChoiceItem>? Items = null,
    DraftView? Draft = null,
    ConfirmBlock? Confirm = null,
    ToolError? Error = null,
    JsonNode? Data = null);

public sealed record TurnResult(
    IReadOnlyList<TurnBlock> Blocks,
    IReadOnlyList<string> Trace,
    bool StoppedByLimit);

/// <summary>
/// The bounded agent loop (L7): the model may only propose calls from the exposed set;
/// everything else is refused deterministically. At most <c>MaxSteps</c> tool rounds run.
/// </summary>
public sealed class ToolLoop(IChatModel model, IMcpToolClient tools, Audit.AuditWriter? audit = null)
{
    public const int MaxSteps = 8;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<TurnResult> RunAsync(AgentSession session, string userText, CancellationToken ct)
    {
        var blocks = new List<TurnBlock>();
        var trace = new List<string>();

        session.Messages.Add(new ChatMessage("user", userText));

        await ReconcileBeforeTurnAsync(session, blocks, trace, ct);

        var stoppedByLimit = false;
        var calledTool = false;

        for (var round = 0; ; round++)
        {
            if (round >= MaxSteps)
            {
                stoppedByLimit = true;
                trace.Add("STEP_LIMIT_REACHED");
                break;
            }

            var available = await tools.ListToolsAsync(
                session.AccessToken, session.Id, session.Step, ct);
            var names = available.Select(t => t.Name).ToHashSet(StringComparer.Ordinal);

            var prompt = new PromptContext(
                session.ClientId,
                session.Step,
                session.State,
                new Dictionary<string, string?>(session.Slots),
                available,
                MaxSteps);

            var request = new ChatRequest(
                [new ChatMessage("system", SystemPromptBuilder.Build(prompt)), .. session.Messages],
                available);

            var response = await model.CompleteAsync(request, ct);

            if (!string.IsNullOrWhiteSpace(response.Text))
            {
                blocks.Add(new TurnBlock("text", response.Text));
                session.Messages.Add(new ChatMessage("assistant", response.Text, response.ToolCalls));
            }
            else if (response.ToolCalls is { Count: > 0 })
            {
                session.Messages.Add(new ChatMessage("assistant", string.Empty, response.ToolCalls));
            }

            if (response.ToolCalls is not { Count: > 0 })
                break;

            foreach (var call in response.ToolCalls)
            {
                trace.Add($"TOOL_CALL_PROPOSED:{call.Name}");
                audit?.Write("TOOL_CALL_PROPOSED", session.Id, session.ClientId, call.Name);

                if (!names.Contains(call.Name))
                {
                    trace.Add($"TOOL_NOT_ALLOWED:{call.Name}");
                    audit?.Write("TOOL_CALL_DENIED", session.Id, session.ClientId, call.Name,
                        "TOOL_NOT_ALLOWED");
                    blocks.Add(new TurnBlock("error", Error: new ToolError(
                        "TOOL_NOT_ALLOWED",
                        $"Инструмент «{call.Name}» недоступен. Доступны только активные инструменты.",
                        false)));
                    session.Messages.Add(new ChatMessage("tool",
                        Guard.UntrustedContent.Wrap("tool-error",
                            JsonSerializer.Serialize(ToolResult.FailResult(
                                "TOOL_NOT_ALLOWED",
                                $"Инструмент «{call.Name}» отсутствует в активном наборе.",
                                false,
                                ToolMeta.Create(Guid.NewGuid().ToString("N"))))),
                        ToolCallId: call.Id, Name: call.Name));
                    return new TurnResult(blocks, trace, false);
                }

                calledTool = true;
                var result = await tools.CallAsync(
                    call.Name, call.Arguments, session.AccessToken, session.Id, session.Step, ct);
                trace.Add(result.Ok ? $"TOOL_CALL_ALLOWED:{call.Name}" : $"TOOL_CALL_DENIED:{call.Name}:{result.Error?.Code}");
                audit?.Write(result.Ok ? "TOOL_CALL_ALLOWED" : "TOOL_CALL_DENIED",
                    session.Id, session.ClientId, call.Name, result.Error?.Code);

                if (!result.Ok)
                {
                    blocks.Add(new TurnBlock("error", Error: result.Error ?? new ToolError(
                        "BANK_ERROR", $"Не удалось выполнить {call.Name}.", false)));
                    session.Messages.Add(new ChatMessage("tool",
                        Guard.UntrustedContent.Wrap(call.Name, JsonSerializer.Serialize(result)),
                        ToolCallId: call.Id, Name: call.Name));
                    continue;
                }

                ApplyTransition(call.Name, session, result, blocks, trace);
                AddResultBlocks(call.Name, result, blocks);

                session.Messages.Add(new ChatMessage("tool",
                    Guard.UntrustedContent.Wrap(call.Name, JsonSerializer.Serialize(result)),
                    ToolCallId: call.Id, Name: call.Name));
            }

            if (calledTool && round + 1 >= MaxSteps)
            {
                stoppedByLimit = true;
                trace.Add("STEP_LIMIT_REACHED");
            }
        }

        session.Trace.AddRange(trace);
        return new TurnResult(blocks, trace, stoppedByLimit);
    }

    /// <summary>
    /// If the previous turn ended in confirmation, check its outcome before asking the
    /// model. This is how the UI's direct confirm call gets back into the dialog.
    /// </summary>
    private async Task ReconcileBeforeTurnAsync(
        AgentSession session, List<TurnBlock> blocks, List<string> trace, CancellationToken ct)
    {
        if (session.ActiveTokenId is null
            || session.State is not ("AWAIT_CONFIRM" or "AWAIT_RECONCILE"))
        {
            return;
        }

        var args = JsonSerializer.SerializeToElement(new { tokenId = session.ActiveTokenId });
        var result = await tools.CallAsync(
            "confirmations.get_status", args, session.AccessToken, session.Id, session.Step, ct);

        var status = result.Ok
            ? result.Data?["status"]?.GetValue<string>()
            : result.Error?.Code;

        trace.Add($"CONFIRM_STATUS:{status ?? "UNKNOWN"}");

        switch (status)
        {
            case "SIGNED":
                blocks.Add(new TurnBlock("text",
                    "Подтверждение выполнено: документ подписан банком."));
                SetIdle(session);
                break;
            case "DECLINED":
                blocks.Add(new TurnBlock("text",
                    "Подтверждение отклонено: документ не подписан."));
                SetIdle(session);
                break;
            case "EXPIRED":
                blocks.Add(new TurnBlock("text",
                    "Срок подтверждения истёк. Запросите подтверждение заново."));
                SetIdle(session);
                break;
            case "PENDING":
                blocks.Add(new TurnBlock("text",
                    "Подтверждение ещё ожидает вашего решения в кабинете. Незавершённых платежей нет."));
                session.State = "AWAIT_CONFIRM";
                session.Step = "AWAIT_CONFIRM";
                break;
            default:
                AddReconcileBlocks(blocks);
                session.State = "AWAIT_RECONCILE";
                session.Step = "AWAIT_RECONCILE";
                break;
        }
    }

    private static void SetIdle(AgentSession session)
    {
        session.State = "IDLE";
        session.Step = "IDLE";
        session.ActiveTokenId = null;
    }

    private static void ApplyTransition(
        string toolName, AgentSession session, ToolResult result, List<TurnBlock> blocks, List<string> trace)
    {
        switch (toolName)
        {
            case "drafts.create":
            case "documents.save":
                if (session.Step is "IDLE" or "TOOL_LOOP" or "EXPLAIN" or "PREPARE")
                {
                    session.State = "DRAFT";
                    session.Step = "DRAFT";
                }
                break;

            case "confirmations.request_payment":
                session.State = "AWAIT_CONFIRM";
                session.Step = "AWAIT_CONFIRM";
                session.ActiveTokenId = result.Data?["tokenId"]?.GetValue<string>();
                break;

            case "confirmations.get_status":
                ApplyConfirmStatus(session, result.Data?["status"]?.GetValue<string>(), blocks, trace);
                break;
        }
    }

    private static void ApplyConfirmStatus(
        AgentSession session, string? status, List<TurnBlock> blocks, List<string> trace)
    {
        switch (status)
        {
            case "SIGNED":
            case "DECLINED":
            case "EXPIRED":
                trace.Add($"CONFIRM_STATUS:{status}");
                SetIdle(session);
                break;
            case "UNKNOWN":
                session.State = "AWAIT_RECONCILE";
                session.Step = "AWAIT_RECONCILE";
                AddReconcileBlocks(blocks);
                break;
            case "PENDING":
                session.State = "AWAIT_CONFIRM";
                session.Step = "AWAIT_CONFIRM";
                break;
        }
    }

    private static void AddReconcileBlocks(List<TurnBlock> blocks)
    {
        blocks.Add(new TurnBlock("text",
            "Банк не подтвердил результат подписи. Статус уточняется — не повторяйте подпись."));
        blocks.Add(new TurnBlock("choices", Items:
        [
            new ChoiceItem("documents.get", "Проверить документ", "Уточнить статус в банке")
        ]));
    }

    private static void AddResultBlocks(string toolName, ToolResult result, List<TurnBlock> blocks)
    {
        if (result.Data is null)
            return;

        if (toolName == "confirmations.request_payment")
        {
            var draftId = result.Data["draftId"]?.GetValue<long>() ?? 0;
            var state = result.Data["state"]?.GetValue<string>() ?? "AWAIT_CONFIRM";
            var document = result.Data["document"]?.Deserialize<DocumentView>(Json);
            var tokenId = result.Data["tokenId"]?.GetValue<string>() ?? string.Empty;
            var expiresAt = result.Data["expiresAt"]?.GetValue<DateTimeOffset>()
                            ?? DateTimeOffset.UtcNow;

            if (document is not null)
            {
                blocks.Add(new TurnBlock("draft",
                    Draft: new DraftView(draftId, state, document)));
                blocks.Add(new TurnBlock("confirm",
                    Confirm: new ConfirmBlock(tokenId, expiresAt, document)));
            }
            else
            {
                blocks.Add(new TurnBlock("data", Data: result.Data.DeepClone()));
            }

            return;
        }

        if (toolName == "documents.save")
        {
            var draft = result.Data.Deserialize<DraftView>(Json);
            if (draft is not null)
            {
                blocks.Add(new TurnBlock("draft", Draft: draft));
                return;
            }
        }

        blocks.Add(new TurnBlock("data", Data: result.Data.DeepClone()));
    }
}
