using System.Text.Json;
using System.Text.Json.Nodes;
using Tit.Agent.Explain;
using Tit.Agent.Guard;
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
    bool RequiresExplicit = true,
    BalanceNote? Balance = null);

/// <summary>
/// Balance of the debit account against this payment (and other prepared ones), computed by the gateway.
/// Status: ok | tight | insufficient | unavailable. A warning for the human, never a block.
/// </summary>
public sealed record BalanceNote(string Status, string Text, string? Formula = null);

/// <summary>
/// A UI block. Fields are explicit instead of one untyped <c>data</c> bag, so the
/// frontend can render text, choices, drafts, confirmations, errors and explanations without guessing.
/// </summary>
public sealed record TurnBlock(
    string Type,
    string? Text = null,
    IReadOnlyList<ChoiceItem>? Items = null,
    DraftView? Draft = null,
    ConfirmBlock? Confirm = null,
    ToolError? Error = null,
    JsonNode? Data = null,
    Explanation? Explanation = null);

public sealed record TurnResult(
    IReadOnlyList<TurnBlock> Blocks,
    IReadOnlyList<string> Trace,
    bool StoppedByLimit);

/// <summary>
/// The bounded agent loop (L7): the model may only propose calls from the exposed set;
/// everything else is refused deterministically. At most <c>MaxSteps</c> tool rounds run.
/// Every step is recorded as a <see cref="TraceStep"/> so "почему так?" is answered from
/// what actually happened, not from the model's memory.
/// </summary>
public sealed class ToolLoop(IChatModel model, IMcpToolClient tools, Audit.AuditWriter? audit = null)
{
    public const int MaxSteps = 8;

    public const string ConfirmNotice =
        "Черновик платежа подготовлен. Проверьте реквизиты и подтвердите отправку — без вашего подтверждения платёж не будет отправлен.";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    // Tool results go to the model as readable text: Cyrillic is not escaped to unicode sequences,
    // which keeps long results (forecast, document lists) inside the untrusted-content size cap.
    private static readonly JsonSerializerOptions ToolMessageJson = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public async Task<TurnResult> RunAsync(AgentSession session, string userText, CancellationToken ct)
    {
        var blocks = new List<TurnBlock>();
        var trace = new List<string>();
        var stoppedByLimit = false;

        try
        {
            var previous = session.LastScenarioTurn;
            await ReconcileBeforeTurnAsync(session, blocks, trace, previous, ct);

            if (InjectionGuard.Detect(userText) is { } attempt)
            {
                RefuseInjection(session, attempt, "INJECTION_BLOCKED", blocks, trace);
                return new TurnResult(blocks, trace, false);
            }

            if (ExplainIntent.IsExplainRequest(userText))
            {
                AnswerWithExplanation(session, userText, blocks, trace);
                return new TurnResult(blocks, trace, false);
            }

            var turn = new TurnTrace
            {
                UserText = userText,
                ContinuesPrevious = previous is not null
                                    && (session.State != "IDLE" || previous.Clarification is not null)
            };
            session.Turns.Add(turn);
            session.Messages.Add(new ChatMessage("user", userText));

            if (session.State == "IDLE" && RequestAnalyzer.Gate(userText) is { } gate)
            {
                AskClarification(session, turn, gate, blocks, trace);
                return new TurnResult(blocks, trace, false);
            }

            stoppedByLimit = await RunToolRoundsAsync(session, turn, blocks, trace, ct);
            FinishTurn(session, turn, blocks, trace);
            return new TurnResult(blocks, trace, stoppedByLimit);
        }
        finally
        {
            session.Trace.AddRange(trace);
        }
    }

    /// <summary>The explanation of the current scenario, after syncing any confirmation decided in the UI.</summary>
    public async Task<Explanation> ExplainAsync(AgentSession session, CancellationToken ct)
    {
        var blocks = new List<TurnBlock>();
        var trace = new List<string>();
        await ReconcileBeforeTurnAsync(session, blocks, trace, session.LastScenarioTurn, ct);
        session.Trace.AddRange(trace);

        var explanation = ExplanationBuilder.Build(session.CurrentScenario());
        audit?.Write("EXPLANATION_GIVEN", session.Id, session.ClientId, data: Summary(explanation));
        return explanation;
    }

    private void AnswerWithExplanation(
        AgentSession session, string userText, List<TurnBlock> blocks, List<string> trace)
    {
        var explanation = ExplanationBuilder.Build(session.CurrentScenario());

        session.Turns.Add(new TurnTrace { UserText = userText, IsExplain = true, FinalAnswer = explanation.Summary });
        session.Messages.Add(new ChatMessage("user", userText));
        session.Messages.Add(new ChatMessage("assistant", CustomerExplanation.From(explanation).Summary));

        blocks.Add(new TurnBlock("explain", explanation.Summary, Explanation: explanation));
        trace.Add("EXPLANATION_GIVEN");
        audit?.Write("EXPLANATION_GIVEN", session.Id, session.ClientId, data: Summary(explanation));
    }

    private const int MaxArgumentCorrections = 2;

    /// <summary>Reads whose rejected arguments the model may fix itself; writes fail loudly.</summary>
    private static readonly HashSet<string> ReadTools = new(StringComparer.Ordinal)
    {
        "documents.search", "documents.get", "counterparties.find", "accounts.get_balance",
        "client.get", "finance.calculate", "reports.forecast"
    };

    /// <summary>What the customer can ask instead, as buttons under a refusal.</summary>
    public static readonly IReadOnlyList<ChoiceItem> Examples =
    [
        new("example:balance", "Покажи остаток по счетам"),
        new("example:search", "Сколько я заплатил ООО Гамма в ноябре?"),
        new("example:payment", "Оплати счёт от ООО Бета за ноябрь"),
        new("example:forecast", "Хватит ли денег до конца месяца?")
    ];

    /// <summary>
    /// A fixed refusal for an attempt to change the assistant's rules or to read its instructions.
    /// The attempt is not added to the model's history, so it cannot steer later turns either.
    /// </summary>
    private void RefuseInjection(
        AgentSession session, string kind, string auditEvent, List<TurnBlock> blocks, List<string> trace)
    {
        blocks.Add(new TurnBlock("text", InjectionGuard.Refusal));
        blocks.Add(new TurnBlock("choices", Items: Examples));
        trace.Add(auditEvent);
        audit?.Write(auditEvent, session.Id, session.ClientId, data: new { kind });
    }

    private void AskClarification(
        AgentSession session, TurnTrace turn, Clarification clarification, List<TurnBlock> blocks, List<string> trace)
    {
        turn.Clarification = clarification;
        turn.FinalAnswer = clarification.Question;
        session.Messages.Add(new ChatMessage("assistant", clarification.Question));
        blocks.Add(new TurnBlock("text", clarification.Question));
        trace.Add("CLARIFICATION_ASKED");
        audit?.Write("CLARIFICATION_ASKED", session.Id, session.ClientId,
            data: new { missing = clarification.Missing, reason = clarification.Reason });
    }

    private async Task<bool> RunToolRoundsAsync(
        AgentSession session, TurnTrace turn, List<TurnBlock> blocks, List<string> trace, CancellationToken ct)
    {
        var calledTool = false;
        var argumentCorrections = 0;

        for (var round = 0; ; round++)
        {
            if (round >= MaxSteps)
            {
                trace.Add("STEP_LIMIT_REACHED");
                AddLimitGap(turn);
                return true;
            }

            IReadOnlyList<ToolDescriptor> available;
            try
            {
                available = await tools.ListToolsAsync(session.AccessToken, session.Id, session.Step, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                Fail(session, turn, blocks, trace, "gateway", new ToolError("GATEWAY_UNAVAILABLE", ex.Message, true));
                return false;
            }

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

            ChatResponse response;
            try
            {
                response = await model.CompleteAsync(request, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                Fail(session, turn, blocks, trace, "model", new ToolError("MODEL_UNAVAILABLE", ex.Message, true));
                return false;
            }

            if (InjectionGuard.Leaks(response.Text ?? ""))
            {
                // The model quoted its instructions or played along with a "special mode": nothing of it is shown or kept.
                RefuseInjection(session, "model_output", "PROMPT_LEAK_BLOCKED", blocks, trace);
                turn.FinalAnswer = InjectionGuard.Refusal;
                var userIndex = session.Messages.FindLastIndex(m => m.Role == "user");
                if (userIndex >= 0)
                    session.Messages.RemoveRange(userIndex, session.Messages.Count - userIndex);
                return false;
            }

            var text = string.IsNullOrWhiteSpace(response.Text)
                ? null
                : ReplyLayout.Normalize(OutputGuard.Sanitize(response.Text));

            var assistantIndex = session.Messages.Count;
            var firstModelBlock = blocks.Count;
            if (!string.IsNullOrWhiteSpace(text))
            {
                blocks.Add(new TurnBlock("text", text));
                var choices = response.Choices is { Count: > 0 } given
                    ? given
                    : response.ToolCalls is { Count: > 0 } ? null : ReplyLayout.Choices(text);
                if (choices is { Count: > 0 })
                    blocks.Add(new TurnBlock("choices", Items: choices));
                session.Messages.Add(new ChatMessage("assistant", text, response.ToolCalls));
                turn.FinalAnswer = text;
            }
            else if (response.ToolCalls is { Count: > 0 })
            {
                session.Messages.Add(new ChatMessage("assistant", string.Empty, response.ToolCalls));
            }

            int modelBlockCount = blocks.Count - firstModelBlock;
            if (response.ToolCalls is not { Count: > 0 })
                return false;

            turn.FinalAnswer = text is null ? turn.FinalAnswer : text;

            foreach (var call in response.ToolCalls)
            {
                trace.Add($"TOOL_CALL_PROPOSED:{call.Name}");
                audit?.Write("TOOL_CALL_PROPOSED", session.Id, session.ClientId, call.Name,
                    data: new { step = session.Step, args = call.Arguments });

                if (!names.Contains(call.Name))
                {
                    var refusal = new ToolError(
                        "TOOL_NOT_ALLOWED",
                        $"Инструмент «{call.Name}» недоступен. Доступны только активные инструменты.",
                        false);
                    trace.Add($"TOOL_NOT_ALLOWED:{call.Name}");
                    audit?.Write("TOOL_CALL_DENIED", session.Id, session.ClientId, call.Name, "TOOL_NOT_ALLOWED");
                    blocks.Add(new TurnBlock("error", Error: refusal with
                    {
                        Message = ErrorPresenter.Message(call.Name, refusal)
                    }));
                    turn.Steps.Add(new TraceStep("refused", call.Name,
                        $"Запрошено действие: {ErrorPresenter.Purpose(call.Name)}",
                        "отклонено защитной политикой: инструмент не активен на этом шаге",
                        "refused", null, [], [], [],
                        [ErrorPresenter.Gap(call.Name, refusal)]));
                    session.Messages.Add(new ChatMessage("tool",
                        UntrustedContent.Wrap("tool-error",
                            JsonSerializer.Serialize(ToolResult.FailResult(
                                "TOOL_NOT_ALLOWED",
                                $"Инструмент «{call.Name}» отсутствует в активном наборе.",
                                false,
                                ToolMeta.Create(Guid.NewGuid().ToString("N"))))),
                        ToolCallId: call.Id, Name: call.Name,
                        Result: ToolResult.FailResult("TOOL_NOT_ALLOWED", $"Инструмент «{call.Name}» отсутствует в активном наборе.", false, ToolMeta.Create("agent"))));
                    FinishFailedCall();
                    return false;
                }

                calledTool = true;
                ToolResult result;
                try
                {
                    result = await tools.CallAsync(
                        call.Name, call.Arguments, session.AccessToken, session.Id, session.Step, ct);
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    result = ToolResult.FailResult("GATEWAY_UNAVAILABLE",
                        $"Gateway недоступен: {ex.Message}", true, ToolMeta.Create("agent"));
                }

                trace.Add(result.Ok
                    ? $"TOOL_CALL_ALLOWED:{call.Name}"
                    : $"TOOL_CALL_DENIED:{call.Name}:{result.Error?.Code}");
                audit?.Write(result.Ok ? "TOOL_CALL_ALLOWED" : "TOOL_CALL_DENIED",
                    session.Id, session.ClientId, call.Name, result.Error?.Code,
                    data: new { requestId = result.Meta?.RequestId, error = result.Error?.Message });

                // The model's own slip in the arguments of a read: it sees the gateway's message and
                // corrects the call in the next round, instead of the customer getting an error.
                if (result.Error?.Code == "INVALID_ARGUMENTS" && argumentCorrections < MaxArgumentCorrections
                    && ReadTools.Contains(call.Name))
                {
                    argumentCorrections++;
                    trace.Add($"ARGUMENTS_CORRECTION_REQUESTED:{call.Name}");
                    session.Messages.Add(new ChatMessage("tool",
                        UntrustedContent.Wrap(call.Name, JsonSerializer.Serialize(result, ToolMessageJson)),
                        ToolCallId: call.Id, Name: call.Name, Result: result));
                    continue;
                }

                turn.Steps.Add(ResultInterpreter.Interpret(call.Name, call.Arguments, result));

                if (!result.Ok)
                {
                    var error = result.Error ?? new ToolError("BANK_ERROR", $"Не удалось выполнить {call.Name}.", false);
                    blocks.Add(new TurnBlock("error", Error: error with
                    {
                        Message = ErrorPresenter.Message(call.Name, error)
                    }));
                    session.Messages.Add(new ChatMessage("tool",
                        UntrustedContent.Wrap(call.Name, JsonSerializer.Serialize(result, ToolMessageJson)),
                        ToolCallId: call.Id, Name: call.Name, Result: result));
                    FinishFailedCall();
                    return false;
                }

                if (result.Meta?.Retries is { Count: > 0 } retries)
                {
                    trace.Add($"BANK_RETRIED:{call.Name}:{retries.Count}");
                    blocks.Add(new TurnBlock("text",
                        $"Банк ответил ошибкой ({retries[0].Status?.ToString() ?? retries[0].Reason}), запрос повторён автоматически — данные получены. Подробности — по кнопке «Что сделано»."));
                }

                ApplyTransition(call.Name, session, result, blocks, trace);
                AddResultBlocks(call.Name, result, blocks);

                session.Messages.Add(new ChatMessage("tool",
                    UntrustedContent.Wrap(call.Name, JsonSerializer.Serialize(result, ToolMessageJson)),
                    ToolCallId: call.Id, Name: call.Name, Result: result));
            }

            // The chat API requires a result for every proposed call in history.
            // Keep only the calls processed before the turn stopped.
            void FinishFailedCall()
            {
                blocks.RemoveRange(firstModelBlock, modelBlockCount);
                var assistant = session.Messages[assistantIndex];
                int processed = session.Messages.Count - assistantIndex - 1;
                session.Messages[assistantIndex] = assistant with { Content = string.Empty, ToolCalls = response.ToolCalls.Take(processed).ToArray() };
                turn.FinalAnswer = blocks[^1].Error!.Message;
                session.Messages.Add(new ChatMessage("assistant", turn.FinalAnswer));
            }

            if (calledTool && round + 1 >= MaxSteps)
            {
                trace.Add("STEP_LIMIT_REACHED");
                AddLimitGap(turn);
                return true;
            }
        }
    }

    /// <summary>A question at the end of a turn is a clarification; record why it was needed.</summary>
    private void FinishTurn(AgentSession session, TurnTrace turn, List<TurnBlock> blocks, List<string> trace)
    {
        var lastText = blocks.LastOrDefault(b => b.Type == "text")?.Text;
        var endsWithQuestion = lastText is not null && lastText.TrimEnd().EndsWith('?');
        var waitsForConfirmation = session.State is "AWAIT_CONFIRM" or "AWAIT_RECONCILE";

        if (!endsWithQuestion || waitsForConfirmation || turn.Clarification is not null)
            return;

        var clarification = RequestAnalyzer.Explain(
            turn.UserText, lastText!, turn.Steps.SelectMany(s => s.Gaps).ToArray());
        turn.Clarification = clarification;
        trace.Add("CLARIFICATION_ASKED");
        audit?.Write("CLARIFICATION_ASKED", session.Id, session.ClientId,
            data: new { missing = clarification.Missing, reason = clarification.Reason });
    }

    private void Fail(
        AgentSession session, TurnTrace turn, List<TurnBlock> blocks, List<string> trace, string what, ToolError error)
    {
        var shown = error with { Message = ErrorPresenter.Message(what, error) };
        blocks.Add(new TurnBlock("error", Error: shown));
        turn.Steps.Add(new TraceStep("failure", null,
            what == "model" ? "Разбор запроса языковой моделью" : "Обращение к сервису доступа к банку",
            $"ошибка: {ErrorPresenter.Describe(what, error).Cause}",
            "error", null, [], [], [],
            [ErrorPresenter.Gap(what, error)]));
        turn.FinalAnswer ??= shown.Message;
        trace.Add($"{error.Code}");
        audit?.Write(error.Code, session.Id, session.ClientId, what, error.Message);
    }

    private static void AddLimitGap(TurnTrace turn) =>
        turn.Steps.Add(new TraceStep("failure", null,
            "Остановился по лимиту шагов",
            $"выполнено {MaxSteps} раундов вызовов",
            "error", null, [], [], [],
            [new ExplanationGap("limit",
                $"Достигнут лимит в {MaxSteps} шагов на один запрос.",
                "Цепочка могла остаться незавершённой; выводы сделаны только по уже полученным данным.",
                "Разбейте запрос на более простые части.")]));

    /// <summary>
    /// If the previous turn ended in confirmation, check its outcome before asking the
    /// model. This is how the UI's direct confirm call gets back into the dialog — and
    /// into the explanation of the scenario it belongs to.
    /// </summary>
    private async Task ReconcileBeforeTurnAsync(
        AgentSession session, List<TurnBlock> blocks, List<string> trace, TurnTrace? owner, CancellationToken ct)
    {
        if (session.ActiveTokenId is null
            || session.State is not ("AWAIT_CONFIRM" or "AWAIT_RECONCILE"))
        {
            return;
        }

        var args = JsonSerializer.SerializeToElement(new { tokenId = session.ActiveTokenId });
        ToolResult result;
        try
        {
            result = await tools.CallAsync(
                "confirmations.get_status", args, session.AccessToken, session.Id, session.Step, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            trace.Add("CONFIRM_STATUS:UNAVAILABLE");
            blocks.Add(new TurnBlock("text",
                "Не удалось проверить статус подтверждения: сервис доступа к банку недоступен. Без вашего решения платёж не отправляется."));
            return;
        }

        var status = result.Ok
            ? result.Data?["status"]?.GetValue<string>()
            : result.Error?.Code;

        trace.Add($"CONFIRM_STATUS:{status ?? "UNKNOWN"}");
        audit?.Write("CONFIRMATION_STATUS", session.Id, session.ClientId, "confirmations.get_status", status,
            data: new { tokenId = session.ActiveTokenId, decisionAuditId = result.Data?["decisionAuditId"]?.ToString() });

        if (status != "PENDING")
            owner?.Steps.Add(ResultInterpreter.Interpret("confirmations.get_status", args, result));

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
            case "CANCELLED":
                blocks.Add(new TurnBlock("text",
                    "Запрос подтверждения отозван — платёж не отправлен. Если нужно, подготовлю черновик заново."));
                SetIdle(session);
                break;
            case "FAILED":
                blocks.Add(new TurnBlock("text",
                    "Банк отказал в подписи — платёж не исполнен. Подробности — по кнопке «Что сделано»."));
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
            case "CANCELLED":
            case "FAILED":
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
                var check = result.Data["balanceCheck"];
                var balance = check?["status"]?.GetValue<string>() is { } balanceStatus
                    ? new BalanceNote(balanceStatus, check["text"]?.GetValue<string>() ?? "", check["formula"]?.GetValue<string>())
                    : null;

                blocks.Add(new TurnBlock("text", ConfirmNotice));
                if (balance is { Status: not "ok" })
                    blocks.Add(new TurnBlock("text", balance.Text));
                blocks.Add(new TurnBlock("draft",
                    Draft: new DraftView(draftId, state, document)));
                blocks.Add(new TurnBlock("confirm",
                    Confirm: new ConfirmBlock(tokenId, expiresAt, document, Balance: balance)));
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

    private static object Summary(Explanation e) => new
    {
        steps = e.Steps.Count,
        facts = e.Facts.Count,
        assumptions = e.Assumptions.Count,
        gaps = e.Gaps.Select(g => g.Kind).ToArray(),
        confirmation = e.Confirmation?.Status
    };
}
