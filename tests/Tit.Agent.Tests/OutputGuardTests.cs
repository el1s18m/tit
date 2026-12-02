using Tit.Agent.Guard;

namespace Tit.Agent.Tests;

public sealed class OutputGuardTests
{
    [Fact]
    public void Hides_tool_names_in_backticks()
    {
        var text = OutputGuard.Sanitize("Инструмент `documents.search` вернул ошибку.");
        Assert.DoesNotContain("documents.search", text);
    }

    [Fact]
    public void Hides_json_paths_and_error_codes()
    {
        var text = OutputGuard.Sanitize("Параметр $.limit: above maximum 100 (INVALID_ARGUMENTS).");
        Assert.DoesNotContain("$.", text);
        Assert.DoesNotContain("INVALID_ARGUMENTS", text);
    }

    [Fact]
    public void Hides_bank_attribute_names()
    {
        var text = OutputGuard.Sanitize("Не удалось записать COMMON_COLUMNS_AMOUNT.");
        Assert.DoesNotContain("COMMON_COLUMNS_AMOUNT", text);
    }

    [Fact]
    public void Keeps_money_dates_and_currency()
    {
        var text = OutputGuard.Sanitize("4200.00 BYN, дата 12.11.2026, УНП 100000222.");
        Assert.Equal("4200.00 BYN, дата 12.11.2026, УНП 100000222.", text);
    }
}
