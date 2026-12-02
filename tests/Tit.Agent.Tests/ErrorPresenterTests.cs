using Tit.Agent.Explain;
using Tit.ToolContracts;

namespace Tit.Agent.Tests;

public sealed class ErrorPresenterTests
{
    [Fact]
    public void Rejected_technical_details_are_hidden_in_chat_and_explanation()
    {
        var error = new ToolError("REJECTED", "Ошибка documents.save: COMMON_COLUMNS_AMOUNT", false);
        Assert.DoesNotContain("documents.save", ErrorPresenter.Message("documents.save", error));
        Assert.DoesNotContain("COMMON_COLUMNS_AMOUNT", ErrorPresenter.Gap("documents.save", error).What);
    }

    [Fact]
    public void Invalid_arguments_hide_json_path_and_code()
    {
        var error = new ToolError("INVALID_ARGUMENTS", "$.limit: above maximum 100", false);

        var text = ErrorPresenter.Message("documents.search", error);

        Assert.DoesNotContain("$.", text);
        Assert.DoesNotContain("INVALID_ARGUMENTS", text);
        Assert.DoesNotContain("above maximum", text);
        Assert.Contains("Не удалось", text);
    }

    [Fact]
    public void Bank_error_does_not_echo_the_bank_message()
    {
        var error = new ToolError("BANK_ERROR", "Неизвестный или read-only атрибут amount", false);

        var text = ErrorPresenter.Message("documents.save", error);

        Assert.DoesNotContain("BANK_ERROR", text);
        Assert.DoesNotContain("read-only", text);
        Assert.DoesNotContain("amount", text);
    }

    [Fact]
    public void Rejected_keeps_the_bank_validation_text()
    {
        var error = new ToolError("REJECTED", "Сумма должна быть положительным числом", false);

        var text = ErrorPresenter.Message("documents.save", error);

        Assert.Contains("Сумма должна быть положительным числом", text);
        Assert.DoesNotContain("REJECTED", text);
    }

    [Fact]
    public void Gap_has_no_error_code_and_no_json_path()
    {
        var error = new ToolError("INVALID_ARGUMENTS", "$.plannedPayments[0]: ожидается объект", false);

        var gap = ErrorPresenter.Gap("reports.forecast", error);
        var all = $"{gap.What} {gap.Impact} {gap.Suggestion}";

        Assert.DoesNotContain("INVALID_ARGUMENTS", all);
        Assert.DoesNotContain("$.", all);
    }

    [Fact]
    public void Refused_tool_name_is_not_echoed()
    {
        var error = new ToolError("TOOL_NOT_ALLOWED", "Инструмент «sign» недоступен.", false);

        var text = ErrorPresenter.Message(null, error);

        Assert.DoesNotContain("sign", text);
        Assert.DoesNotContain("TOOL_NOT_ALLOWED", text);
    }
}
