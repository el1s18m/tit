using System.Globalization;
using System.Text.Json;
using Tit.Bank.Contracts;
using Tit.ToolContracts;
using Tit.ToolGateway.Bank;

namespace Tit.ToolGateway.Tools;

/// <summary>
/// Server-side cash forecast for one account: "will the money last until date X?".
/// <para>
/// Inputs are only what the bank returns (balance, payment documents of this account) plus
/// payments/receipts the user names explicitly. Every number in the answer comes with the
/// formula that produced it, and everything the forecast cannot see is returned as a gap.
/// </para>
/// <list type="bullet">
/// <item>History: executed (17041) and accepted (17020) debits from this account over the last 90 days —
/// already reflected in the balance, used only to estimate the regular spending rate.</item>
/// <item>Known upcoming debits: drafts (17000) and documents ready to sign (17010) on this account —
/// not yet debited, subtracted in full.</item>
/// <item>Regular spending over the horizon = history total × horizon days / covered days.</item>
/// </list>
/// </summary>
public sealed class ReportsForecastTool(IBankApiClient bank, TimeProvider? clock = null) : ToolBase
{
    public const int LookbackDays = 90;
    public const int MinCoverageDays = 30;
    private const int PageSize = 100;
    private const int MaxPages = 10;
    private const int MaxUserItems = 20;
    private const int MaxListedItems = 10;

    private const int Draft = 17000;
    private const int ReadyToSign = 17010;
    private const int Accepted = 17020;
    private const int Executed = 17041;

    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    public override ToolDescriptor Descriptor { get; } = new(
        "reports.forecast",
        "Прогноз остатка по счёту: хватит ли денег до даты. Считает на сервере по данным банка: " +
        "остаток, средний расход по исполненным платежам этого счёта за 90 дней, подготовленные, но не отправленные " +
        "платежи. По умолчанию — до конца текущего месяца; months или days задают другой горизонт. " +
        "plannedPayments и expectedIncome — суммы, которые назвал пользователь (не придумывай их). " +
        "Возвращает вывод, формулы, факты, допущения и пробелы.",
        Schemas.Parse("""
        {
          "type": "object",
          "properties": {
            "account": { "type": "string", "minLength": 28, "maxLength": 34 },
            "months": { "type": "integer", "minimum": 1, "maximum": 12 },
            "days": { "type": "integer", "minimum": 1, "maximum": 366 },
            "plannedPayments": { "type": "array" },
            "expectedIncome": { "type": "array" }
          },
          "required": ["account"],
          "additionalProperties": false
        }
        """),
        new ToolAnnotations(ReadOnly: true, Destructive: false, Idempotent: true, OpenWorld: false),
        new ToolPolicy(SideEffect.Read, ["accounts:read", "documents:read"], 50));

    protected override async Task<ToolResult> ExecuteAsync(ToolContext ctx, JsonElement args, CancellationToken ct)
    {
        var meta = ToolMeta.Create(Guid.NewGuid().ToString("N"));
        var account = args.GetProperty("account").GetString()!;

        if (args.TryGetProperty("months", out _) && args.TryGetProperty("days", out _))
            return Fail("INVALID_ARGUMENTS", "$: укажите либо months, либо days, но не оба сразу", false, meta);

        var planned = ReadUserItems(args, "plannedPayments", out var plannedError);
        if (plannedError is not null)
            return Fail("INVALID_ARGUMENTS", plannedError, false, meta);
        var income = ReadUserItems(args, "expectedIncome", out var incomeError);
        if (incomeError is not null)
            return Fail("INVALID_ARGUMENTS", incomeError, false, meta);

        var asOf = DateOnly.FromDateTime(_clock.GetLocalNow().DateTime);
        var (horizonEnd, horizonLabel) = Horizon(args, asOf);
        var horizonDays = Math.Max(1, horizonEnd.DayNumber - asOf.DayNumber);

        var balanceDto = await bank.GetBalanceAsync(account, ctx.AccessToken, ct);
        var currency = balanceDto.Currency.AlphaCode;
        var balance = ParseAmount(balanceDto.Balance) ?? 0m;

        var (documents, truncated) = await LoadDocumentsAsync(ctx, ct);

        var historyFrom = asOf.AddDays(-LookbackDays);
        var history = new List<Item>();
        var upcoming = new List<Item>();
        var otherAccounts = 0;
        var noAccount = 0;
        var unreadable = 0;

        foreach (var document in documents)
        {
            var debit = Attr(document, "COMMON_COLUMNS_CUSTOMER_ACCOUNT");
            if (string.IsNullOrWhiteSpace(debit))
            {
                noAccount++;
                continue;
            }
            if (!string.Equals(debit, account, StringComparison.OrdinalIgnoreCase))
            {
                otherAccounts++;
                continue;
            }

            var amount = ParseAmount(Attr(document, "COMMON_COLUMNS_AMOUNT"));
            var date = ParseDate(Attr(document, "COMMON_COLUMNS_DOC_DATE"))
                       ?? ParseDate(Attr(document, "COMMON_COLUMNS_DATE_EXECUTION"));
            var counterparty = Attr(document, "COMMON_COLUMNS_CONTRAGENT");

            switch (document.Status.Id)
            {
                case Executed or Accepted:
                    if (amount is not > 0m || date is null)
                    {
                        unreadable++;
                        continue;
                    }
                    if (date < historyFrom || date > asOf)
                    {
                        continue;
                    }
                    history.Add(new Item(document.Id, date, amount.Value, counterparty, document.Status.Name, "bank"));
                    break;

                case Draft or ReadyToSign:
                    if (amount is not > 0m)
                        continue; // an empty draft is not a debit
                    upcoming.Add(new Item(document.Id, date, amount.Value, counterparty, document.Status.Name, "bank"));
                    break;
            }
        }

        upcoming.AddRange(planned);
        history.Sort((a, b) => a.Date!.Value.CompareTo(b.Date!.Value));

        // Regular spending rate.
        var historyTotal = history.Sum(h => h.Amount);
        var earliest = history.Count > 0 ? history[0].Date!.Value : (DateOnly?)null;
        var spanDays = earliest is null ? 0 : asOf.DayNumber - earliest.Value.DayNumber + 1;
        var coverageDays = Math.Clamp(spanDays, MinCoverageDays, LookbackDays);
        var regular = Round(historyTotal * horizonDays / coverageDays);
        var monthlyRate = Round(historyTotal * 30 / coverageDays);

        var upcomingTotal = upcoming.Sum(u => u.Amount);
        var incomeTotal = income.Sum(i => i.Amount);
        var projected = balance - upcomingTotal - regular + incomeTotal;
        var projectedKnownOnly = balance - upcomingTotal + incomeTotal;
        var enough = projected >= 0m;
        var horizonText = horizonEnd.ToString("dd.MM.yyyy", Inv);

        // Calculations, in the order a person would check them.
        var calculations = new List<string>();
        if (history.Count > 0)
        {
            calculations.Add(history.Count <= MaxListedItems
                ? $"Расход по счёту за {spanDays} дн. (с {earliest:dd.MM.yyyy} по {asOf:dd.MM.yyyy}) = {string.Join(" + ", history.Select(h => F(h.Amount)))} = {F(historyTotal)} {currency}"
                : $"Расход по счёту за {spanDays} дн. (с {earliest:dd.MM.yyyy} по {asOf:dd.MM.yyyy}) = сумма {history.Count} платежей = {F(historyTotal)} {currency}");
        }
        calculations.Add(
            $"Ожидаемый регулярный расход за {horizonDays} дн. = {F(historyTotal)} × {horizonDays} / {coverageDays} = {F(regular)} {currency}");
        if (upcoming.Count > 0)
            calculations.Add($"Подготовленные и запланированные списания = {Sum(upcoming)} {currency}");
        if (income.Count > 0)
            calculations.Add($"Ожидаемые поступления (названы вами) = {Sum(income)} {currency}");

        var formula = $"{F(balance)} − {F(upcomingTotal)} − {F(regular)}"
                      + (income.Count > 0 ? $" + {F(incomeTotal)}" : "")
                      + $" = {F(projected)}";
        calculations.Add(enough
            ? $"Прогноз остатка на {horizonText} = {formula} {currency} — денег хватит"
            : $"Прогноз остатка на {horizonText} = {formula} {currency} — не хватит, дефицит {F(-projected)} {currency}");

        var verdict = Verdict(enough, projected, projectedKnownOnly, regular, horizonText, horizonLabel, currency);

        return Ok(new
        {
            account,
            currency,
            asOf = asOf.ToString("dd.MM.yyyy", Inv),
            horizon = new { to = horizonText, days = horizonDays, label = horizonLabel },
            balance = F(balance),
            verdict,
            enough,
            projected = F(projected),
            shortfall = enough ? null : F(-projected),
            projectedKnownOnly = F(projectedKnownOnly),
            formula,
            calculations,
            history = new
            {
                from = historyFrom.ToString("dd.MM.yyyy", Inv),
                to = asOf.ToString("dd.MM.yyyy", Inv),
                lookbackDays = LookbackDays,
                spanDays,
                coverageDays,
                documentsCount = history.Count,
                total = F(historyTotal),
                items = history.TakeLast(MaxListedItems).Select(View).ToArray()
            },
            regularOutflow = F(regular),
            monthlyRate = F(monthlyRate),
            upcoming = new { total = F(upcomingTotal), items = upcoming.Select(View).ToArray() },
            expectedIncome = new { total = F(incomeTotal), items = income.Select(View).ToArray() },
            basis = Basis(history.Count, historyTotal, upcoming.Count(u => u.Source == "bank"), otherAccounts, currency),
            gaps = Gaps(history.Count, spanDays, earliest, income.Count > 0, truncated, noAccount, unreadable),
            assumptions = Assumptions(coverageDays, spanDays, history.Count, monthlyRate, currency)
        }, meta);
    }

    private static string Verdict(bool enough, decimal projected, decimal knownOnly, decimal regular,
        string horizonText, string horizonLabel, string currency)
    {
        if (knownOnly < 0m)
            return $"Не хватит даже на уже подготовленные платежи: без учёта обычных расходов к {horizonText} остаток будет {F(knownOnly)} {currency}.";

        if (!enough)
            return $"Не хватит {horizonLabel}: с учётом обычного расхода ({F(regular)} {currency}) к {horizonText} ожидается дефицит {F(-projected)} {currency}. " +
                   $"Уже подготовленные платежи покрываются: без регулярных трат останется {F(knownOnly)} {currency}.";

        return $"Хватит {horizonLabel}: к {horizonText} на счёте ожидается около {F(projected)} {currency}.";
    }

    private static string Basis(int historyCount, decimal total, int upcomingFromBank, int otherAccounts, string currency)
    {
        var text = historyCount > 0
            ? $"Средний расход посчитан по {historyCount} исполненным платежам с этого счёта за последние {LookbackDays} дней на сумму {F(total)} {currency}"
            : $"За последние {LookbackDays} дней исполненных платежей с этого счёта нет";
        text += upcomingFromBank > 0
            ? $"; отдельно вычтены {upcomingFromBank} подготовленных, но ещё не отправленных платежа(ей)."
            : "; подготовленных, но не отправленных платежей по счёту нет.";
        if (otherAccounts > 0)
            text += $" Платежи с других счетов клиента ({otherAccounts}) в расчёт не входят.";
        return text;
    }

    private static object[] Gaps(int historyCount, int spanDays, DateOnly? earliest, bool incomeGiven, bool truncated,
        int noAccount, int unreadable)
    {
        var gaps = new List<object>
        {
            incomeGiven
                ? Gap("no_data",
                    "Поступления учтены только те, что вы назвали: в API банка нет выписки по зачислениям.",
                    "Другие зачисления до конца срока увеличат остаток — прогноз осторожный.",
                    null)
                : Gap("no_data",
                    "Поступления на счёт не учтены: в API банка нет выписки по зачислениям.",
                    "Если до конца срока придут деньги, фактический остаток будет больше прогноза.",
                    "Назовите ожидаемые поступления (сумму и от кого) — я пересчитаю прогноз с ними.")
        };

        if (historyCount == 0)
        {
            gaps.Add(Gap("no_data",
                $"За последние {LookbackDays} дней исполненных платежей с этого счёта нет — обычный расход принят равным нулю.",
                "Если регулярные траты есть (аренда, зарплата, налоги), прогноз завышен на их сумму.",
                "Назовите плановые платежи до конца срока — я вычту их."));
        }
        else if (spanDays < LookbackDays)
        {
            gaps.Add(Gap("incomplete",
                $"История платежей по счёту есть только за {spanDays} дн. (с {earliest:dd.MM.yyyy}), а не за {LookbackDays}.",
                "Средний расход по короткой истории менее надёжен: редкие крупные платежи (налоги, аренда) могли в неё не попасть.",
                "Если такие платежи ожидаются до конца срока, назовите их — я учту их отдельно."));
        }

        gaps.Add(Gap("no_data",
            "Будущие платежи, которых ещё нет в банке даже черновиком, известны только как средний расход.",
            "Разовый крупный платёж в этот период сделает остаток меньше прогноза.",
            "Назовите сумму и назначение — я вычту её в расчёте."));

        if (truncated)
            gaps.Add(Gap("limit",
                $"Банк вернул больше {PageSize * MaxPages} документов, прочитаны первые {PageSize * MaxPages}.",
                "Часть истории могла не попасть в средний расход.",
                null));

        var skipped = noAccount + unreadable;
        if (skipped > 0)
            gaps.Add(Gap("incomplete",
                $"{skipped} документ(ов) пропущено: не указан счёт списания, дата или сумма.",
                "Если это платежи с этого счёта, расход занижен.",
                null));

        return gaps.ToArray();
    }

    private static string[] Assumptions(int coverageDays, int spanDays, int historyCount, decimal monthlyRate, string currency)
    {
        var list = new List<string>
        {
            $"Траты в ближайшие дни будут в среднем такими же, как в последние {coverageDays} дн.: около {F(monthlyRate)} {currency} за 30 дней.",
            "Документы «Исполнен» и «Принят банком» уже списаны с остатка; «Черновик» и «Готов к подписанию» ещё нет и будут отправлены до конца срока."
        };
        if (historyCount > 0 && spanDays < MinCoverageDays)
            list.Add($"История короче {MinCoverageDays} дней, поэтому расход делится на {MinCoverageDays} дней — иначе один недавний платёж завысил бы темп трат.");
        if (historyCount > 0)
            list.Add("Разовые крупные платежи в истории не исключены — если такой был, обычный расход завышен.");
        return list.ToArray();
    }

    private static object Gap(string kind, string what, string impact, string? suggestion) =>
        new { kind, what, impact, suggestion };

    private static (DateOnly End, string Label) Horizon(JsonElement args, DateOnly asOf)
    {
        if (args.TryGetProperty("days", out var d))
        {
            var days = d.GetInt32();
            return (asOf.AddDays(days), $"на {days} дн.");
        }

        if (args.TryGetProperty("months", out var m))
        {
            var months = m.GetInt32();
            return (asOf.AddMonths(months), $"на {months} мес.");
        }

        var end = new DateOnly(asOf.Year, asOf.Month, DateTime.DaysInMonth(asOf.Year, asOf.Month));
        return (end, "до конца месяца");
    }

    private async Task<(List<DocumentDto> Documents, bool Truncated)> LoadDocumentsAsync(ToolContext ctx, CancellationToken ct)
    {
        var all = new List<DocumentDto>();
        for (var page = 0; page < MaxPages; page++)
        {
            var batch = await bank.SearchDocumentsAsync(
                ctx.ClientId, new DocumentQuery("PAYDOCBY", null, null, null, PageSize, Offset: page * PageSize),
                ctx.AccessToken, ct);
            all.AddRange(batch);
            if (batch.Count < PageSize)
                return (all, false);
        }
        return (all, true);
    }

    private static List<Item> ReadUserItems(JsonElement args, string name, out string? error)
    {
        error = null;
        var items = new List<Item>();
        if (!args.TryGetProperty(name, out var array))
            return items;

        if (array.GetArrayLength() > MaxUserItems)
        {
            error = $"$.{name}: не больше {MaxUserItems} элементов";
            return items;
        }

        var index = 0;
        foreach (var element in array.EnumerateArray())
        {
            var path = $"$.{name}[{index++}]";
            if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty("amount", out var amountElement))
            {
                error = $"{path}: ожидается объект {{ amount, note }}";
                return items;
            }

            foreach (var property in element.EnumerateObject())
            {
                if (property.Name is not ("amount" or "note"))
                {
                    error = $"{path}.{property.Name}: unknown property";
                    return items;
                }
            }

            decimal? amount = amountElement.ValueKind switch
            {
                JsonValueKind.Number => amountElement.GetDecimal(),
                JsonValueKind.String => ParseAmount(amountElement.GetString()),
                _ => null
            };
            if (amount is not > 0m || amount > 1_000_000_000m || decimal.Round(amount.Value, 2) != amount)
            {
                error = $"{path}.amount: ожидается положительная сумма с точностью до копеек";
                return items;
            }

            string? note = null;
            if (element.TryGetProperty("note", out var noteElement))
            {
                if (noteElement.ValueKind != JsonValueKind.String || noteElement.GetString()!.Length > 200)
                {
                    error = $"{path}.note: ожидается строка до 200 символов";
                    return items;
                }
                note = noteElement.GetString();
            }

            items.Add(new Item(null, null, amount.Value, note, null, "user"));
        }
        return items;
    }

    private static object View(Item item) => new
    {
        id = item.Id,
        date = item.Date?.ToString("dd.MM.yyyy", Inv),
        amount = F(item.Amount),
        description = item.Description,
        status = item.Status,
        source = item.Source
    };

    private static string Sum(List<Item> items) =>
        items.Count == 1 ? F(items[0].Amount) : $"{string.Join(" + ", items.Select(i => F(i.Amount)))} = {F(items.Sum(i => i.Amount))}";

    private static string? Attr(DocumentDto document, string name) =>
        document.Attributes.FirstOrDefault(a => a.EnumName == name)?.Value;

    private static decimal? ParseAmount(string? value) =>
        decimal.TryParse(value, NumberStyles.Number, Inv, out var amount) ? amount : null;

    private static DateOnly? ParseDate(string? value) =>
        DateOnly.TryParseExact(value, "dd.MM.yyyy", Inv, DateTimeStyles.None, out var date) ? date : null;

    private static decimal Round(decimal value) => decimal.Round(value, 2, MidpointRounding.AwayFromZero);

    private static string F(decimal value) => value.ToString("0.00", Inv);

    private sealed record Item(long? Id, DateOnly? Date, decimal Amount, string? Description, string? Status, string Source);
}
