using Tit.ToolGateway.Cabinet;

namespace Tit.ToolGateway.Tests;

public sealed class PeriodResolverTests
{
    [Fact]
    public void Current_year_when_month_is_not_in_the_future()
    {
        Assert.True(PeriodResolver.TryResolveMonth(
            11, null, new DateOnly(2026, 12, 2), out var period, out _));

        Assert.Equal("2026-11-01", period.From);
        Assert.Equal("2026-11-30", period.To);
        Assert.Equal("ноябрь 2026", period.Label);
    }

    [Fact]
    public void Previous_year_when_month_is_in_the_future()
    {
        Assert.True(PeriodResolver.TryResolveMonth(
            11, null, new DateOnly(2026, 1, 15), out var period, out _));

        Assert.Equal("2025-11-01", period.From);
        Assert.Equal("2025-11-30", period.To);
    }

    [Fact]
    public void Explicit_year_wins()
    {
        Assert.True(PeriodResolver.TryResolveMonth(
            11, 2023, new DateOnly(2026, 12, 2), out var period, out _));

        Assert.Equal("2023-11-01", period.From);
        Assert.Equal("2023-11-30", period.To);
    }

    [Fact]
    public void December_on_the_last_day_stays_in_the_current_year()
    {
        Assert.True(PeriodResolver.TryResolveMonth(
            12, null, new DateOnly(2026, 12, 31), out var period, out _));

        Assert.Equal("2026-12-01", period.From);
        Assert.Equal("2026-12-31", period.To);
    }

    [Fact]
    public void Rejects_month_out_of_range()
    {
        Assert.False(PeriodResolver.TryResolveMonth(0, null, new DateOnly(2026, 12, 2), out _, out var error));
        Assert.Contains("Месяц", error);
    }
}
