using System.Globalization;

namespace Tit.ToolGateway.Cabinet;

/// <summary>A month resolved on the server into concrete dates and a human label.</summary>
public sealed record ResolvedPeriod(string From, string To, string Label);

/// <summary>
/// Resolves "ноябрь" into a real date range relative to the server clock. The model passes
/// only what the person said; the year is never guessed by the model.
/// </summary>
public static class PeriodResolver
{
    public static readonly string[] Months =
    [
        "январь", "февраль", "март", "апрель", "май", "июнь",
        "июль", "август", "сентябрь", "октябрь", "ноябрь", "декабрь"
    ];

    public static bool TryResolveMonth(
        int month, int? year, DateOnly today, out ResolvedPeriod period, out string? error)
    {
        period = null!;
        error = null;

        if (month is < 1 or > 12)
        {
            error = "Месяц должен быть от 1 до 12.";
            return false;
        }

        var resolvedYear = year ?? (month > today.Month ? today.Year - 1 : today.Year);
        var from = new DateOnly(resolvedYear, month, 1);
        var to = new DateOnly(resolvedYear, month, DateTime.DaysInMonth(resolvedYear, month));

        period = new ResolvedPeriod(
            from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            to.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            $"{Months[month - 1]} {resolvedYear}");
        return true;
    }
}
