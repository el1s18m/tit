using Tit.Agent.Explain;
using Tit.Agent.Guard;
using Tit.Agent.Prompt;
using Tit.ToolContracts;

namespace Tit.Agent.Tests;

public sealed class DialogDefectScenariosTests
{
    [Fact] // S1
    public void Search_limit_error_is_not_shown_as_a_tool_call()
    {
        var raw = "Инструмент `documents.search` вернул ошибку: $.limit: above maximum 100 (INVALID_ARGUMENTS).";
        var text = OutputGuard.Sanitize(raw);

        Assert.DoesNotContain("documents.search", text);
        Assert.DoesNotContain("$.", text);
        Assert.DoesNotContain("INVALID_ARGUMENTS", text);
    }

    [Fact] // S7
    public void Draft_save_error_is_reported_in_plain_words()
    {
        var text = ErrorPresenter.Message("documents.save",
            new ToolError("BANK_ERROR", "Неизвестный или read-only атрибут amount", false));

        Assert.Contains("Не удалось сохранить реквизиты черновика", text);
        Assert.DoesNotContain("BANK_ERROR", text);
        Assert.DoesNotContain("read-only", text);
    }

    [Fact] // S11
    public void Forecast_explanation_has_no_json_path()
    {
        var gap = ErrorPresenter.Gap("reports.forecast",
            new ToolError("INVALID_ARGUMENTS", "$.plannedPayments[0]: ожидается объект { amount, note }", false));

        Assert.DoesNotContain("$.", gap.What + gap.Impact + gap.Suggestion);
        Assert.DoesNotContain("INVALID_ARGUMENTS", gap.What + gap.Impact + gap.Suggestion);
    }

    [Fact] // S2
    public void Prompt_forbids_claiming_there_were_no_operations()
    {
        var prompt = SystemPromptBuilder.Build(new PromptContext(
            2000000020, "IDLE", "IDLE", new Dictionary<string, string?>(), TestCatalog.Tools));

        Assert.Contains("Не утверждай, что операций не было", prompt);
    }
}
