using System.Text.Json;
using System.Text.Json.Nodes;
using Tit.Agent.Llm;
using Tit.Agent.Prompt;
using Tit.Agent.Sessions;
using Tit.Agent.Tools;
using Tit.ToolContracts;

namespace Tit.Agent.Llm;

public sealed record TurnBlock(string Type, string? Text = null, JsonNode? Data = null);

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

    public async Task<TurnResult> RunAsync(AgentSession session, string userText, CancellationToken ct)
    {
        var blocks = new List<TurnBlock>();
        var trace = new List<string>();

        var available = await tools.ListToolsAsync(session.AccessToken, ct);
        var names = available.Select(t => t.Name).ToHashSet(StringComparer.Ordinal);

        session.Messages.Add(new ChatMessage("user", userText));

        var stoppedByLimit = false;
        var calledTool = false;

        for (var step = 0; ; step++)
        {
            if (step >= MaxSteps)
            {
                stoppedByLimit = true;
                trace.Add("STEP_LIMIT_REACHED");
                break;
            }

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
                    blocks.Add(new TurnBlock("error",
                        $"Инструмент «{call.Name}» недоступен. Доступны только активные инструменты."));
                    session.Messages.Add(new ChatMessage("tool",
                        Guard.UntrustedContent.Wrap("tool-error",
                            JsonSerializer.Serialize(ToolResult.FailResult(
                                "TOOL_NOT_ALLOWED",
                                $"Инструмент «{call.Name}» отсутствует в активном наборе.",
                                false,
                                ToolMeta.Create(Guid.NewGuid().ToString("N")))))));
                    return new TurnResult(blocks, trace, false);
                }

                calledTool = true;
                var result = await tools.CallAsync(call.Name, call.Arguments, session.AccessToken, ct);
                trace.Add(result.Ok ? $"TOOL_CALL_ALLOWED:{call.Name}" : $"TOOL_CALL_DENIED:{call.Name}:{result.Error?.Code}");
                audit?.Write(result.Ok ? "TOOL_CALL_ALLOWED" : "TOOL_CALL_DENIED",
                    session.Id, session.ClientId, call.Name, result.Error?.Code);

                if (result.Ok && call.Name == "confirmations.request_payment")
                {
                    session.State = "AWAIT_CONFIRM";
                    session.Step = "AWAIT_CONFIRM";
                }

                blocks.Add(new TurnBlock("data", Data: JsonSerializer.SerializeToNode(result)));
                session.Messages.Add(new ChatMessage("tool",
                    Guard.UntrustedContent.Wrap(call.Name, JsonSerializer.Serialize(result))));
            }

            if (calledTool && step + 1 >= MaxSteps)
            {
                stoppedByLimit = true;
                trace.Add("STEP_LIMIT_REACHED");
            }
        }

        session.Trace.AddRange(trace);
        return new TurnResult(blocks, trace, stoppedByLimit);
    }
}
