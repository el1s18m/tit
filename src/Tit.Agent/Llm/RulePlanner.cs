using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Tit.ToolContracts;

namespace Tit.Agent.Llm;

/// <summary>
/// Deterministic planner used when no local LLM is available, so every demo scenario works on any machine.
/// <para>
/// It plays the model's role in the same tool loop: proposes one gateway tool call at a time, reads the
/// structured result, and finally answers. It never invents money facts — every number in its replies
/// comes from a tool result (sums go through <c>finance.calculate</c>, forecasts through <c>reports.forecast</c>),
/// and it never signs: a payment ends at <c>confirmations.request_payment</c>, the human decides in the UI.
/// </para>
/// Flows: search / "сколько заплатил" by counterparty and month; payment from a previous document
/// (with a choice when several fit, alternatives when the counterparty is unknown); balance; forecast.
/// </summary>
public sealed partial class RulePlanner(TimeProvider? clock = null) : IChatModel
{
    /// <summary>Marks the question after which a document number from the user means "pay like this one".</summary>
    public const string ChooseMarker = "Какой платёж взять за основу?";

    private const string Greeting =
        "Я помогу с банковскими операциями:\n" +
        "- покажу остаток по счетам;\n" +
        "- найду платежи и посчитаю, сколько вы заплатили;\n" +
        "- подготовлю черновик платежа — отправите его вы сами;\n" +
        "- построю прогноз, хватит ли денег.\n\n" +
        "Выберите пример ниже или напишите свой вопрос.";

    private static ChatResponse Welcome() => new(Greeting, null, ToolLoop.Examples);

    /// <summary>One item per line, as a Markdown list after the sentence that introduces it.</summary>
    private static string Bullets(IEnumerable<string> items) => "\n" + string.Join("\n", items.Select(i => "- " + i));

    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    public Task<ChatResponse> CompleteAsync(ChatRequest request, CancellationToken ct) =>
        Task.FromResult(Plan(request));

    private ChatResponse Plan(ChatRequest request)
    {
        var messages = request.Messages;
        var userIndex = LastIndex(messages, m => m.Role == "user");
        if (userIndex < 0)
            return Welcome();

        var turn = new Turn(
            Query.Parse(messages[userIndex].Content, DateOnly.FromDateTime(_clock.GetLocalNow().DateTime)),
            messages.Skip(userIndex + 1).Where(m => m.Role == "tool").Select(m => new Done(m.Name ?? "", m.Result)).ToList(),
            request.Tools.Select(t => t.Name).ToHashSet(StringComparer.Ordinal),
            messages.Take(userIndex).LastOrDefault(m => m.Role == "assistant" && !string.IsNullOrWhiteSpace(m.Content))?.Content);

        if (turn.Results.Count > 0 && turn.Results[^1].Result is not { Ok: true })
            return Failed(turn.Results[^1]);

        var q = turn.Query;
        if (q.DocumentId is { } documentId && (q.IsPayment || turn.PreviousAnswer?.Contains(ChooseMarker) == true))
            return PayFromDocument(turn, documentId);
        if (q.IsForecast)
            return Forecast(turn);
        if (q.IsPayment)
            return Payment(turn);
        if (q.IsBalance)
            return Balance(turn);
        if (q.IsSearch && (q.Counterparty is not null || q.Unp is not null || q.Period is not null))
            return Search(turn);
        if (q.IsSearch)
            return Say("Уточните, чьи платежи показать: назовите контрагента (например, «ООО Гамма») или период («за ноябрь»).");

        return Welcome();
    }

    // ---------------------------------------------------------------- search / "сколько заплатил"

    private ChatResponse Search(Turn turn)
    {
        var q = turn.Query;
        CounterpartyDto? counterparty = null;
        if (q.Counterparty is not null || q.Unp is not null)
        {
            var resolved = ResolveCounterparty(turn, c => $"Покажи платежи {c.Name}, УНП {c.Unp}{PeriodWords(q)}");
            if (resolved.Response is not null)
                return resolved.Response;
            counterparty = resolved.Counterparty;
        }

        if (turn.Last("documents.search") is not { } search)
        {
            var args = new JsonObject { ["docType"] = "PAYDOCBY", ["limit"] = 50 };
            if (counterparty is not null) args["counterpartyId"] = counterparty.Unp;
            if (q.Period is { } p)
            {
                args["dateFrom"] = p.From.ToString("yyyy-MM-dd", Inv);
                args["dateTo"] = p.To.ToString("yyyy-MM-dd", Inv);
            }
            return turn.Call("documents.search", args);
        }

        var who = counterparty?.Name ?? "всем контрагентам";
        var period = q.Period?.Text ?? "за всё время";
        var paid = Documents(search).Where(d => d.StatusId is 17041 or 17020).ToList();
        if (paid.Count == 0)
        {
            return Say($"По выбранным условиям ({who}, {period}) исполненных платежей не нашлось. " +
                       "Могу расширить период или поискать по другим условиям.");
        }

        var listed = paid.Take(15).ToList();
        var lines = Bullets(listed.Select(d => $"№{d.Id} от {d.Date} на {d.Amount} {d.Currency}"));
        var tail = paid.Count > listed.Count ? $"\n\nПоказаны первые {listed.Count} из {paid.Count}." : "";

        if (!q.IsSum)
            return Say($"Платежи по {who} {period}:{lines}{tail}");

        if (turn.Last("finance.calculate") is not { } sum)
        {
            return turn.Call("finance.calculate",
                new JsonObject { ["expression"] = string.Join("+", listed.Select(d => d.Amount)) });
        }

        var total = Str(sum.Data, "result") ?? Str(sum.Data, "value") ?? "?";
        return Say($"{Capitalize(period)} вы заплатили {who} {total} {listed[0].Currency} — " +
                   $"{Count(listed.Count, "платёж", "платежа", "платежей")}:{lines}{tail}\n\n" +
                   "Сумма посчитана сервером точно, по данным банка.");
    }

    // ---------------------------------------------------------------- payment

    private ChatResponse Payment(Turn turn)
    {
        var q = turn.Query;
        if (turn.Last("drafts.create") is not null)
            return AfterDraft(turn);

        if (q.Counterparty is null && q.Unp is null && q.Iban is null)
            return Say("Кому платить? Назовите получателя (например, «ООО Бета») — реквизиты я возьму из ваших прошлых платежей.");

        string? counterpartyKey;
        string name;
        if (q.Iban is not null && q.Counterparty is null && q.Unp is null)
        {
            counterpartyKey = q.Iban;
            name = $"получателю со счётом {q.Iban}";
        }
        else
        {
            var amountText = q.Amount is { } a ? $" {F(a)} BYN" : "";
            var resolved = ResolveCounterparty(turn, c => $"Оплати {c.Name}, УНП {c.Unp}, счёт {c.Account}{amountText}{PeriodWords(q)}");
            if (resolved.Response is not null)
                return resolved.Response;
            counterpartyKey = q.Iban ?? resolved.Counterparty!.Unp;
            name = resolved.Counterparty!.Name;
        }

        if (turn.Last("documents.search") is not { } search)
        {
            var args = new JsonObject { ["docType"] = "PAYDOCBY", ["counterpartyId"] = counterpartyKey, ["limit"] = 50 };
            if (q.Period is { } p)
            {
                args["dateFrom"] = p.From.ToString("yyyy-MM-dd", Inv);
                args["dateTo"] = p.To.ToString("yyyy-MM-dd", Inv);
            }
            return turn.Call("documents.search", args);
        }

        var period = q.Period is null ? "" : $" {q.Period.Text}";
        // Only payments the bank already accepted are a safe template; drafts may be half-filled.
        var history = Documents(search).Where(d => d.StatusId is 17041 or 17020).OrderByDescending(d => d.SortDate).ToList();
        if (history.Count == 0)
        {
            return Say($"Платежей {name}{period} в банке не нашёл — реквизиты брать неоткуда, а угадывать их я не буду. " +
                       "Назовите другой период или подготовьте новый платёж в кабинете.");
        }

        if (q.Amount is { } amount)
        {
            var same = history.Where(d => d.AmountValue == amount).ToList();
            if (same.Count == 1)
                return turn.Call("drafts.create", new JsonObject { ["sourceDocumentId"] = same[0].Id, ["amount"] = F(amount) });
            if (same.Count > 1)
                return Choose(same, $"Нашёл {Count(same.Count, "платёж", "платежа", "платежей")} {name}{period} на {F(amount)} BYN.", null);

            return Choose(history.Take(5).ToList(),
                $"Платежа {name}{period} на {F(amount)} BYN в истории нет. Могу взять реквизиты одного из прошлых платежей и поставить сумму {F(amount)} BYN.",
                amount);
        }

        if (history.Count == 1)
            return turn.Call("drafts.create", new JsonObject { ["sourceDocumentId"] = history[0].Id });

        return Choose(history.Take(5).ToList(),
            $"Нашёл {Count(history.Count, "платёж", "платежа", "платежей")} {name}{period} — выбрать за вас не могу: ошибка в документе стоила бы денег.",
            null);
    }

    private ChatResponse PayFromDocument(Turn turn, long documentId)
    {
        if (turn.Last("drafts.create") is null)
            return turn.Call("drafts.create", new JsonObject { ["sourceDocumentId"] = documentId });
        return AfterDraft(turn);
    }

    /// <summary>Draft exists: set the new amount if the user chose one, then ask the human to confirm.</summary>
    private ChatResponse AfterDraft(Turn turn)
    {
        var created = turn.Last("drafts.create")!;
        var draftId = created.Data?["draftId"]?.GetValue<long>() ?? 0;

        if (turn.Last("confirmations.request_payment") is { } confirm)
        {
            var document = confirm.Data?["document"];
            var note = Str(confirm.Data?["balanceCheck"], "text");
            return Say($"Черновик №{draftId} на {Str(document, "amount")} {Str(document, "currency")} для {Str(document?["counterparty"], "name")} готов. " +
                       "Проверьте реквизиты в карточке и подтвердите или отклоните — без вашего решения платёж не будет отправлен." +
                       (note is null ? "" : $" {note}"));
        }

        var draftAmount = Str(created.Data?["attributes"], "COMMON_COLUMNS_AMOUNT");
        if (turn.Query.NewAmount is { } newAmount && draftAmount != F(newAmount) && turn.Last("drafts.update") is null)
        {
            return turn.Call("drafts.update", new JsonObject
            {
                ["draftId"] = draftId,
                ["attributes"] = new JsonObject { ["COMMON_COLUMNS_AMOUNT"] = F(newAmount) }
            });
        }

        return turn.Call("confirmations.request_payment", new JsonObject { ["draftId"] = draftId });
    }

    private static ChatResponse Choose(List<Doc> documents, string intro, decimal? newAmount)
    {
        var choices = documents.Select(d => new ChoiceItem(
            $"doc:{d.Id}",
            newAmount is { } a
                ? $"Документ №{d.Id}, новая сумма {F(a)} BYN"
                : $"Документ №{d.Id} — {d.Amount} {d.Currency}, {d.Date}",
            $"{d.Counterparty}: {d.Purpose}")).ToList();
        var list = Bullets(documents.Select(d => $"№{d.Id} от {d.Date} на {d.Amount} {d.Currency}"));
        return new ChatResponse($"{intro}\n\nВарианты:{list}\n\n{ChooseMarker}", null, choices);
    }

    // ---------------------------------------------------------------- balance

    private ChatResponse Balance(Turn turn)
    {
        var q = turn.Query;
        var balances = turn.All("accounts.get_balance");
        if (balances.Count == 0)
        {
            if (q.Iban is not null)
                return turn.Call("accounts.get_balance", new JsonObject { ["account"] = q.Iban });

            if (turn.Last("client.get") is not { } client)
                return turn.Call("client.get", new JsonObject());

            var accounts = Accounts(client);
            if (accounts.Count == 0)
                return Say("В профиле клиента нет счетов — показать остаток не по чему.");
            return turn.CallMany("accounts.get_balance",
                accounts.Select(a => new JsonObject { ["account"] = a }).ToList());
        }

        var lines = balances.Select(b => $"{Str(b.Data, "accountNumber")}: {Str(b.Data, "balance")} {Str(b.Data?["currency"], "alphaCode")}");
        return Say($"Остаток по данным банка:{Bullets(lines)}");
    }

    // ---------------------------------------------------------------- forecast

    private ChatResponse Forecast(Turn turn)
    {
        var q = turn.Query;
        if (turn.Last("reports.forecast") is { } forecast)
            return Say(ForecastReply(forecast, q.Iban is null ? turn.Last("client.get") : null));

        var account = q.Iban;
        if (account is null)
        {
            if (turn.Last("client.get") is not { } client)
            {
                return turn.Tools.Contains("client.get")
                    ? turn.Call("client.get", new JsonObject())
                    : Say("По какому счёту построить прогноз? Назовите номер счёта (BY…), и я посчитаю, хватит ли денег до конца месяца.");
            }

            var accounts = Accounts(client);
            if (accounts.Count == 0)
                return Say("В профиле клиента нет счетов — прогноз строить не по чему.");
            account = accounts[0];
        }

        var args = new JsonObject { ["account"] = account };
        if (q.HorizonDays is { } days) args["days"] = days;
        else if (q.HorizonMonths is { } months) args["months"] = months;
        if (q.Amount is { } amount)
        {
            var note = q.Counterparty is null ? "платёж из вашего вопроса" : $"оплата {q.CounterpartyText}";
            args["plannedPayments"] = new JsonArray(new JsonObject { ["amount"] = F(amount), ["note"] = note });
        }
        return turn.Call("reports.forecast", args);
    }

    /// <summary>Repeats the server's verdict word for word: the planner adds no numbers of its own.</summary>
    private static string ForecastReply(Done forecast, Done? client)
    {
        var verdict = Str(forecast.Data, "verdict");
        if (verdict is null)
            return "Прогноз построить не удалось — причина показана выше.";

        var accountNote = "";
        if (client is not null)
        {
            var accounts = Accounts(client);
            var used = Str(forecast.Data, "account");
            var others = accounts.Where(a => a != used).ToList();
            accountNote = $" Считал по основному счёту {used} (первый в профиле)" + (others.Count > 0
                ? $"; счёт {string.Join(", ", others)} не учитывал — деньги на разных счетах не взаимозаменяемы без перевода. Назовите счёт, если нужен другой."
                : ".");
        }

        return $"{verdict}{accountNote} Это оценка, а не факт: формулы, допущения и чего не хватает в данных — по вопросу «почему?».";
    }

    // ---------------------------------------------------------------- shared steps

    /// <summary>Finds exactly one counterparty, or returns the answer to give instead (unknown / ambiguous).</summary>
    private static (CounterpartyDto? Counterparty, ChatResponse? Response) ResolveCounterparty(
        Turn turn, Func<CounterpartyDto, string> choiceText)
    {
        var q = turn.Query;
        var finds = turn.All("counterparties.find");
        if (finds.Count == 0)
        {
            var args = q.Unp is not null
                ? new JsonObject { ["unp"] = q.Unp }
                : new JsonObject { ["name"] = q.Counterparty };
            return (null, turn.Call("counterparties.find", args));
        }

        var found = Counterparties(finds[0]);
        if (found.Count == 1)
            return (found[0], null);

        if (found.Count > 1)
        {
            var exact = q.Iban is null ? null : found.FirstOrDefault(c => c.Account == q.Iban);
            if (exact is not null)
                return (exact, null);

            var list = Bullets(found.Select(c => $"{c.Name}, УНП {c.Unp}, счёт {c.Account}"));
            return (null, new ChatResponse(
                $"Нашёл {Count(found.Count, "контрагента", "контрагента", "контрагентов")} по запросу «{q.CounterpartyText ?? q.Unp}»:{list}\n\n" +
                "Счета разные, а ошибка в получателе стоила бы денег, поэтому выбрать за вас не могу. Какой из них?",
                null,
                found.Select(c => new ChoiceItem($"cp:{c.Unp}:{c.Account}", choiceText(c), c.Bank)).ToList()));
        }

        // Unknown counterparty: show what exists instead of failing or guessing.
        if (finds.Count == 1)
            return (null, turn.Call("counterparties.find", new JsonObject()));

        var all = Counterparties(finds[1]);
        if (all.Count == 0)
            return (null, Say($"Контрагента «{q.CounterpartyText ?? q.Unp}» нет, и справочник контрагентов пуст."));

        var names = Bullets(all.Select(c => $"{c.Name} (УНП {c.Unp})"));
        var amount = q.Amount is { } a ? $" {F(a)} BYN" : "";
        return (null, new ChatResponse(
            $"Контрагента «{q.CounterpartyText ?? q.Unp}» нет в вашем справочнике — " +
            (q.IsPayment ? "платёж ему подготовить не могу, реквизиты взять неоткуда." : "платежей ему быть не может.") +
            $"\n\nВаши контрагенты:{names}\n\nВыберите получателя или уточните название.",
            null,
            all.Take(5).Select(c => new ChoiceItem(
                $"cp:{c.Unp}",
                q.IsPayment ? $"Оплати {c.Name}{amount}" : $"Покажи платежи {c.Name}{PeriodWords(q)}",
                $"УНП {c.Unp}")).ToList()));
    }

    private static ChatResponse Failed(Done failed)
    {
        var error = failed.Result?.Error;
        return error?.Code switch
        {
            "AMOUNT_CONFLICT" => Say($"{error.Message}"),
            "TOOL_NOT_ALLOWED" => Say("Сейчас это действие недоступно: сначала завершите текущее подтверждение платежа в карточке."),
            "DRAFT_INCOMPLETE" => Say($"{error.Message}"),
            _ => Say("Не удалось получить данные из банка — что именно не получилось, показано выше. Можно повторить запрос чуть позже.")
        };
    }

    // ---------------------------------------------------------------- reading results

    private static List<Doc> Documents(Done search) =>
        (search.Data?["items"] as JsonArray ?? [])
        .OfType<JsonObject>()
        .Select(d => new Doc(
            d["id"]?.GetValue<long>() ?? 0,
            d["status"]?["id"]?.GetValue<int>() ?? 0,
            Str(d, "date") ?? "без даты",
            Str(d, "amount") ?? "0.00",
            Str(d, "currency") ?? "BYN",
            Str(d["counterparty"], "name") ?? "",
            Str(d, "purpose") ?? ""))
        .ToList();

    private static List<CounterpartyDto> Counterparties(Done find) =>
        (find.Data?["items"] as JsonArray ?? [])
        .OfType<JsonObject>()
        .Select(c => new CounterpartyDto(
            Str(c, "name") ?? "", Str(c, "unp") ?? "", Str(c, "account") ?? "", Str(c, "bank") ?? ""))
        .ToList();

    private static List<string> Accounts(Done client) =>
        (client.Data?["accounts"] as JsonArray ?? []).Select(a => a?.GetValue<string>()).OfType<string>().ToList();

    private static string? Str(JsonNode? node, string key)
    {
        if (node?[key] is not JsonValue value) return null;
        if (value.TryGetValue<string>(out var s)) return string.IsNullOrWhiteSpace(s) ? null : s;
        return value.ToJsonString();
    }

    private static string PeriodWords(Query q) => q.Period is null ? "" : $" {q.Period.Text}";

    private static ChatResponse Say(string text) => new(text, null);

    private static string F(decimal value) => value.ToString("0.00", Inv);

    private static string Capitalize(string text) => text.Length == 0 ? text : char.ToUpper(text[0]) + text[1..];

    private static string Count(int n, string one, string few, string many)
    {
        var mod100 = n % 100;
        var mod10 = n % 10;
        var word = mod100 is >= 11 and <= 14 ? many : mod10 == 1 ? one : mod10 is >= 2 and <= 4 ? few : many;
        return $"{n} {word}";
    }

    private static int LastIndex(IReadOnlyList<ChatMessage> messages, Func<ChatMessage, bool> predicate)
    {
        for (var i = messages.Count - 1; i >= 0; i--)
            if (predicate(messages[i])) return i;
        return -1;
    }

    // ---------------------------------------------------------------- types

    private sealed record Done(string Tool, ToolResult? Result)
    {
        public JsonNode? Data => Result?.Data;
    }

    private sealed record CounterpartyDto(string Name, string Unp, string Account, string Bank);

    private sealed record Doc(long Id, int StatusId, string Date, string Amount, string Currency, string Counterparty, string Purpose)
    {
        public decimal AmountValue => decimal.TryParse(Amount, NumberStyles.Number, Inv, out var v) ? v : 0m;

        public DateOnly SortDate => DateOnly.TryParseExact(Date, "dd.MM.yyyy", Inv, DateTimeStyles.None, out var d) ? d : DateOnly.MinValue;
    }

    private sealed record Turn(Query Query, List<Done> Results, HashSet<string> Tools, string? PreviousAnswer)
    {
        public Done? Last(string tool) => Results.LastOrDefault(r => r.Tool == tool);

        public List<Done> All(string tool) => Results.Where(r => r.Tool == tool).ToList();

        public ChatResponse Call(string tool, JsonObject args) => CallMany(tool, [args]);

        public ChatResponse CallMany(string tool, IReadOnlyList<JsonObject> args)
        {
            if (!Tools.Contains(tool))
                return Say("Сейчас это действие недоступно: сначала завершите текущее подтверждение платежа в карточке.");

            return new ChatResponse(null, args
                .Select(a => new ToolCall(Guid.NewGuid().ToString("N"), tool,
                    JsonDocument.Parse(a.ToJsonString()).RootElement.Clone()))
                .ToList());
        }
    }

    public sealed record Period(DateOnly From, DateOnly To, string Text);

    /// <summary>What the planner understood from the user's words. Pure parsing, no bank data.</summary>
    public sealed partial record Query(
        string Text,
        bool IsForecast,
        bool IsPayment,
        bool IsSearch,
        bool IsSum,
        bool IsBalance,
        string? Counterparty,
        string? CounterpartyText,
        string? Unp,
        string? Iban,
        long? DocumentId,
        decimal? Amount,
        decimal? NewAmount,
        Period? Period,
        int? HorizonDays,
        int? HorizonMonths)
    {
        private static readonly string[] MonthStems =
            ["январ", "феврал", "март", "апрел", "ма", "июн", "июл", "август", "сентябр", "октябр", "ноябр", "декабр"];

        private static readonly string[] MonthNames =
            ["январь", "февраль", "март", "апрель", "май", "июнь", "июль", "август", "сентябрь", "октябрь", "ноябрь", "декабрь"];

        public static Query Parse(string text, DateOnly today)
        {
            var lower = text.ToLowerInvariant();
            var rest = text;

            var iban = IbanRx().Match(text.ToUpperInvariant()) is { Success: true } i ? i.Value : null;
            rest = Regex.Replace(rest, @"(?i)\bBY\d{2}[A-Z0-9]{24}\b", " ");

            long? documentId = null;
            if (DocNumberRx().Match(rest) is { Success: true } doc)
            {
                documentId = long.Parse(doc.Groups[1].Value, Inv);
                rest = DocNumberRx().Replace(rest, " ");
            }

            var unp = UnpRx().Match(rest) is { Success: true } u ? u.Value : null;
            rest = UnpRx().Replace(rest, " ");
            rest = DateRx().Replace(rest, " ");

            int? horizonDays = null, horizonMonths = null;
            if (HorizonRx().Match(rest.ToLowerInvariant()) is { Success: true } h && int.TryParse(h.Groups["n"].Value, out var n) && n > 0)
            {
                if (h.Groups["unit"].Value.StartsWith('д')) horizonDays = Math.Min(n, 366);
                else horizonMonths = Math.Min(n, 12);
                rest = HorizonRx().Replace(rest.ToLowerInvariant(), " ");
            }

            var period = ParsePeriod(rest, today, out rest);

            decimal? amount = null;
            if (AmountRx().Match(rest) is { Success: true } m
                && decimal.TryParse(m.Groups[1].Value.Replace(',', '.'), NumberStyles.Number, Inv, out var parsed)
                && parsed > 0)
            {
                amount = parsed;
            }

            var (counterparty, counterpartyText) = ParseCounterparty(text);

            return new Query(
                text,
                IsForecast: ForecastRx().IsMatch(lower),
                IsPayment: PaymentRx().IsMatch(lower),
                IsSearch: SearchRx().IsMatch(lower) || OrgRx().IsMatch(text),
                IsSum: SumRx().IsMatch(lower),
                IsBalance: BalanceRx().IsMatch(lower),
                counterparty,
                counterpartyText,
                unp,
                iban,
                documentId,
                amount,
                NewAmount: lower.Contains("новая сумма") ? amount : null,
                period,
                horizonDays,
                horizonMonths);
        }

        private static Period? ParsePeriod(string text, DateOnly today, out string rest)
        {
            rest = text;
            var match = MonthRx().Match(text);
            if (!match.Success)
                return null;

            var stem = match.Groups["m"].Value.ToLowerInvariant();
            var month = Array.FindIndex(MonthStems, s => stem.StartsWith(s, StringComparison.Ordinal) && (s != "ма" || stem.Length <= 3)) + 1;
            if (month <= 0)
                return null;

            var year = match.Groups["y"].Success
                ? int.Parse(match.Groups["y"].Value, Inv)
                : month > today.Month ? today.Year - 1 : today.Year;

            rest = MonthRx().Replace(text, " ");
            var from = new DateOnly(year, month, 1);
            return new Period(from, from.AddMonths(1).AddDays(-1), $"за {MonthNames[month - 1]} {year}");
        }

        private static (string? Stem, string? Text) ParseCounterparty(string text)
        {
            if (OrgRx().Match(text) is { Success: true } org)
                return (Stem(org.Groups["name"].Value), $"{org.Groups["form"].Value} {org.Groups["name"].Value}");

            if (QuotedRx().Match(text) is { Success: true } quoted)
                return (Stem(quoted.Groups[1].Value), quoted.Groups[1].Value);

            foreach (Match word in CapitalizedRx().Matches(text))
            {
                var value = word.Value;
                if (MonthRx().IsMatch(value) || value is "Почему" or "Покажи" or "Сколько" or "Оплати" or "Хватит")
                    continue;
                return (Stem(value), value);
            }

            return (null, null);
        }

        /// <summary>"Гамме" → "Гамм", "Бета" → "Бет": the bank matches names by substring.</summary>
        private static string Stem(string word)
        {
            var trimmed = word.Trim();
            var stem = trimmed.TrimEnd('а', 'я', 'е', 'и', 'о', 'у', 'ы', 'ю', 'ё', 'ь', 'й', 'А', 'Я', 'Е', 'И', 'О', 'У', 'Ы', 'Ю', 'Ь');
            return stem.Length >= 3 ? stem : trimmed;
        }

        [GeneratedRegex(@"\bBY\d{2}[A-Z0-9]{24}\b")]
        private static partial Regex IbanRx();

        [GeneratedRegex(@"№\s*(\d{5,})")]
        private static partial Regex DocNumberRx();

        [GeneratedRegex(@"(?<![\d.,])\d{9}(?![\d.,])")]
        private static partial Regex UnpRx();

        [GeneratedRegex(@"\b\d{1,2}\.\d{1,2}\.\d{2,4}\b")]
        private static partial Regex DateRx();

        [GeneratedRegex(@"на\s+(?<n>\d{1,3})\s*(?<unit>мес|дн|ден)\w*")]
        private static partial Regex HorizonRx();

        [GeneratedRegex(@"(?i)(?<m>январ\w*|феврал\w*|март\w*|апрел\w*|ма[йяе]\b|июн\w*|июл\w*|август\w*|сентябр\w*|октябр\w*|ноябр\w*|декабр\w*)(\s+(?<y>20\d{2}))?")]
        private static partial Regex MonthRx();

        [GeneratedRegex(@"(?<![\w.,])(\d{1,9}(?:[.,]\d{1,2})?)(?![\w,]|\.\d)")]
        private static partial Regex AmountRx();

        [GeneratedRegex(@"(?<form>ООО|ОАО|ЗАО|ИП|УП|ЧУП|ЧТУП|ОДО|СООО|ИООО)\s+[«""]?(?<name>[А-ЯЁA-Z][А-ЯЁа-яёA-Za-z\-]+)")]
        private static partial Regex OrgRx();

        [GeneratedRegex(@"[«""]([^«»""]{2,})[»""]")]
        private static partial Regex QuotedRx();

        [GeneratedRegex(@"(?<=\S\s+)[А-ЯЁ][а-яё]{2,}")]
        private static partial Regex CapitalizedRx();

        [GeneratedRegex(@"(хватит|хватает|прогноз|останется|остаток на конец|до конца месяца)")]
        private static partial Regex ForecastRx();

        [GeneratedRegex(@"(\bоплати\b|\bоплатить|\bзаплати\b|\bзаплатить|\bпереведи|\bперевести|(подготовь|сделай|создай|оформи)\s+(новый\s+)?(платёж|платеж|перевод|оплату))")]
        private static partial Regex PaymentRx();

        [GeneratedRegex(@"(сколько|покажи|найди|какие|список|платеж|платёж|операци|заплатил|потратил|перевёл|перевел)")]
        private static partial Regex SearchRx();

        [GeneratedRegex(@"(сколько|итого|сумм|всего)")]
        private static partial Regex SumRx();

        [GeneratedRegex(@"(баланс|остат|сколько денег)")]
        private static partial Regex BalanceRx();
    }
}
