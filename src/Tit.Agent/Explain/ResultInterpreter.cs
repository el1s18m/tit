using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Tit.ToolContracts;

namespace Tit.Agent.Explain;

/// <summary>
/// Reads a tool result at the moment it arrives and records, in plain Russian, what was
/// asked, what came back, which facts it established, which numbers were computed, which
/// assumptions were made and what is missing. The explanation is assembled from these records.
/// </summary>
public static class ResultInterpreter
{
    private const int MaxListedDocuments = 5;
    private static readonly TimeSpan Minsk = TimeSpan.FromHours(3);

    private static readonly string[] Months =
    [
        "январь", "февраль", "март", "апрель", "май", "июнь",
        "июль", "август", "сентябрь", "октябрь", "ноябрь", "декабрь"
    ];

    public static readonly IReadOnlyDictionary<string, string> RequiredRequisites = new Dictionary<string, string>
    {
        ["COMMON_COLUMNS_DOC_DATE"] = "дата документа",
        ["COMMON_COLUMNS_DOC_NUMBER"] = "номер документа",
        ["COMMON_COLUMNS_CUSTOMER_ACCOUNT"] = "счёт списания",
        ["COMMON_COLUMNS_AMOUNT"] = "сумма",
        ["PAYMENT_PURPOSE"] = "назначение платежа",
        ["COMMON_COLUMNS_CONTRAGENT"] = "получатель",
        ["COMMON_COLUMNS_CONTRAGENT_IDENTIFICATION_NUMBER"] = "УНП получателя",
        ["COMMON_COLUMNS_CONTRAGENT_ACCOUNT"] = "счёт получателя",
        ["COMMON_COLUMNS_CONTRAGENT_BANK_BIC"] = "БИК банка получателя"
    };

    public static TraceStep Interpret(string tool, JsonElement args, ToolResult result)
    {
        var requestId = result.Meta?.RequestId;

        if (!result.Ok)
        {
            var error = result.Error ?? new ToolError("BANK_ERROR", "Неизвестная ошибка.", false);
            var gap = ErrorPresenter.Gap(tool, error);
            if (result.Meta?.Retries is { Count: > 0 } failedRetries)
            {
                gap = gap with
                {
                    What = $"{gap.What} Запрос повторялся автоматически: {Attempts(failedRetries.Count + 1)} подряд завершились ошибкой ({Reasons(failedRetries)})."
                };
            }
            return new TraceStep(
                gap.Kind == "refused" ? "refused" : "tool",
                tool,
                ActionOf(tool, args),
                $"ошибка: {ErrorPresenter.Describe(tool, error).Cause}",
                gap.Kind == "refused" ? "refused" : "error",
                requestId, [], [], [], [gap]);
        }

        var data = result.Data;
        var source = requestId is null ? $"API: {tool}" : $"API: {tool}, запрос {Short(requestId)}";
        var facts = new List<ExplanationFact>();
        var calculations = new List<string>();
        var assumptions = new List<ExplanationAssumption>();
        var gaps = new List<ExplanationGap>();
        ExplanationConfirmation? confirmation = null;
        var status = "ok";
        string resultText;
        string? customerResult = null;

        switch (tool)
        {
            case "documents.search":
            {
                var items = data?["items"] as JsonArray ?? [];
                var count = data?["count"]?.GetValue<int>() ?? items.Count;
                if (count == 0)
                {
                    status = "empty";
                    resultText = "документов не найдено";
                    gaps.Add(new ExplanationGap("no_data",
                        $"Поиск документов ({DescribeFilters(args)}) вернул пустой список.",
                        "Вывод о платежах по этим условиям сделать нельзя — я не подставляю данные, которых нет в банке.",
                        "Расширьте период, проверьте название или УНП контрагента, уберите фильтр статуса."));
                }
                else
                {
                    resultText = customerResult = $"найдено документов: {count}";
                    foreach (var item in items.Take(MaxListedDocuments))
                        facts.Add(new ExplanationFact(DescribeDocument(item), source));
                    if (count > MaxListedDocuments)
                        facts.Add(new ExplanationFact($"Ещё документов в выборке: {count - MaxListedDocuments}.", source));

                    var limit = Int(args, "limit") ?? 20;
                    if (count >= limit)
                        gaps.Add(new ExplanationGap("limit",
                            $"Выборка ограничена {limit} документами.",
                            "Если документов больше, часть могла не попасть в ответ, и итоговые суммы могут быть неполными.",
                            "Сузьте период или уточните контрагента."));
                }
                break;
            }

            case "documents.get":
                resultText = "документ получен";
                if (data is not null)
                    facts.Add(new ExplanationFact(DescribeDocument(data), source));
                break;

            case "counterparties.find":
            {
                var items = data?["items"] as JsonArray ?? [];
                if (items.Count == 0)
                {
                    status = "empty";
                    resultText = "контрагент не найден";
                    gaps.Add(new ExplanationGap("no_data",
                        $"В справочнике контрагентов нет совпадений ({DescribeFilters(args)}).",
                        "Реквизиты получателя неизвестны, поэтому платёж по ним подготовить нельзя.",
                        "Проверьте написание названия или укажите УНП."));
                }
                else
                {
                    resultText = customerResult = $"найдено контрагентов: {items.Count}";
                    foreach (var item in items.Take(MaxListedDocuments))
                    {
                        facts.Add(new ExplanationFact(
                            $"Контрагент {S(item, "name")}: УНП {S(item, "unp")}, счёт {S(item, "account")}, банк {S(item, "bank")} (БИК {S(item, "bic")}).",
                            source));
                    }

                    if (items.Count > 1)
                        gaps.Add(new ExplanationGap("ambiguous",
                            $"По запросу найдено несколько контрагентов ({items.Count}).",
                            "Получатель однозначно не определён — без вашего выбора черновик не готовится.",
                            "Выберите контрагента по названию или УНП."));
                }
                break;
            }

            case "accounts.get_balance":
            {
                var account = S(data, "accountNumber") ?? Str(args, "account");
                var currency = S(data?["currency"], "alphaCode") ?? "";
                customerResult = MoneyResult(data, "balance", currency);
                resultText = $"остаток {S(data, "balance")} {currency}".TrimEnd();
                facts.Add(new ExplanationFact($"Остаток на счёте {account}: {S(data, "balance")} {currency}.".Replace(" .", "."), source));
                break;
            }

            case "client.get":
            {
                var accounts = (data?["accounts"] as JsonArray)?.Select(a => a?.GetValue<string>()).ToArray() ?? [];
                resultText = customerResult = $"счетов: {accounts.Length}";
                facts.Add(new ExplanationFact(
                    $"Клиент {S(data, "name")}, УНП {S(data, "unp")}; счета: {(accounts.Length == 0 ? "нет" : string.Join(", ", accounts))}.",
                    source));
                if (accounts.Length == 0)
                    gaps.Add(new ExplanationGap("no_data", "У клиента нет открытых счетов.",
                        "Остаток и прогноз посчитать не по чему.", null));
                break;
            }

            case "finance.calculate":
                resultText = $"{S(data, "expression")} = {S(data, "value")}";
                calculations.Add($"{S(data, "expression")} = {S(data, "value")} (точный расчёт на сервере, не «в уме»)");
                break;

            case "reports.forecast":
            {
                var currency = S(data, "currency") ?? "";
                customerResult = MoneyResult(data, "projected", currency);
                var horizon = data?["horizon"];
                resultText = S(data, "verdict")
                    ?? $"прогноз остатка на {S(horizon, "to")}: {S(data, "projected")} {currency}";
                facts.Add(new ExplanationFact(
                    $"Остаток на счёте {S(data, "account")} на {S(data, "asOf") ?? "сегодня"}: {S(data, "balance")} {currency}.", source));
                if (S(data, "basis") is { } basis)
                    facts.Add(new ExplanationFact(basis, source));

                foreach (var item in (data?["upcoming"]?["items"] as JsonArray ?? []).OfType<JsonObject>())
                {
                    var what = S(item, "description") is { } d ? $" ({d})" : "";
                    if (S(item, "source") == "user")
                        assumptions.Add(new ExplanationAssumption(
                            $"Учтён платёж, который назвали вы: {S(item, "amount")} {currency}{what}.", false, null));
                    else
                        facts.Add(new ExplanationFact(
                            $"Ещё не отправлен и вычтен из остатка: документ №{S(item, "id")}{what} на {S(item, "amount")} {currency}, статус «{S(item, "status")}».",
                            source));
                }

                foreach (var item in (data?["expectedIncome"]?["items"] as JsonArray ?? []).OfType<JsonObject>())
                {
                    var what = S(item, "description") is { } d ? $" ({d})" : "";
                    assumptions.Add(new ExplanationAssumption(
                        $"Учтено поступление, которое назвали вы: {S(item, "amount")} {currency}{what}.", true,
                        "Если деньги не придут к сроку, остаток будет меньше на эту сумму."));
                }

                if (data?["calculations"] is JsonArray lines && lines.Count > 0)
                {
                    calculations.AddRange(lines.Select(n => n?.GetValue<string>()).OfType<string>());
                }
                else
                {
                    calculations.Add($"Прогноз остатка = {S(data, "formula") ?? S(data, "projected")} {currency}");
                }

                foreach (var a in (data?["assumptions"] as JsonArray ?? []).Select(n => n?.GetValue<string>()).OfType<string>())
                {
                    assumptions.Add(new ExplanationAssumption(a, true,
                        "Это допущение, а не факт из банка: если оно не выполнится, фактический остаток будет другим."));
                }

                foreach (var g in data?["gaps"] as JsonArray ?? [])
                {
                    if (g is JsonObject gap)
                        gaps.Add(new ExplanationGap(
                            S(gap, "kind") ?? "no_data",
                            S(gap, "what") ?? "",
                            S(gap, "impact") ?? "Прогноз может отличаться от реального остатка на величину неучтённых сумм.",
                            S(gap, "suggestion")));
                    else if (g?.GetValue<string>() is { } text)
                        gaps.Add(new ExplanationGap("no_data", text,
                            "Прогноз может отличаться от реального остатка на величину неучтённых сумм.",
                            "Если знаете ожидаемые поступления или списания, назовите их — я учту их в расчёте."));
                }
                break;
            }

            case "drafts.create":
            case "drafts.update":
            case "documents.save":
            {
                var attributes = data?["attributes"] as JsonObject ?? AttributesOf(data?["document"]);
                var draftId = S(data, "draftId");
                var state = S(data, "state");
                var source_ = Int(args, "sourceDocumentId");
                resultText = $"черновик №{draftId}, состояние {StateName(state)}";
                facts.Add(new ExplanationFact($"Черновик №{draftId}: {DescribeRequisites(attributes)}.", source));
                if (source_ is not null)
                    facts.Add(new ExplanationFact(
                        $"Реквизиты получателя, сумма и назначение скопированы из документа №{source_}, полученного из банка; номер и дата — новые.",
                        source));

                var missing = Missing(attributes);
                if (missing.Count > 0)
                    gaps.Add(new ExplanationGap("incomplete",
                        $"В черновике не заполнены: {string.Join(", ", missing)}.",
                        "Без этих реквизитов банк не примет документ к подписи, поэтому подтверждение пока не запрашивается.",
                        "Назовите недостающие реквизиты."));
                break;
            }

            case "drafts.cancel":
                resultText = $"черновик №{S(data, "draftId")} отменён";
                facts.Add(new ExplanationFact($"Черновик №{S(data, "draftId")} отменён; в банк он не отправлялся.", source));
                break;

            case "confirmations.request_payment":
            {
                var document = data?["document"];
                var expires = Time(S(data, "expiresAt"));
                resultText = $"запрошено ваше подтверждение (действует до {expires})";
                status = "confirmation";
                facts.Add(new ExplanationFact($"Предъявленные реквизиты: {DescribeDocumentRequisites(document)}.", source));

                var check = data?["balanceCheck"];
                switch (S(check, "status"))
                {
                    case "ok" or "tight" or "insufficient":
                        facts.Add(new ExplanationFact(
                            $"Остаток на счёте списания {S(check, "account")}: {S(check, "balance")} {S(check, "currency")}.", source));
                        calculations.Add($"Остаток после платежа = {S(check, "formula")} {S(check, "currency")}" +
                                         (S(check?["otherPending"], "count") is { } n && n != "0"
                                             ? $" (вычтены ещё {n} подготовленных, но не отправленных платежа с этого счёта)"
                                             : ""));
                        if (S(check, "status") != "ok")
                            assumptions.Add(new ExplanationAssumption(
                                "Платёж подготовлен, несмотря на нехватку денег: решение за вами, я только предупреждаю.", true,
                                S(check, "text")));
                        break;
                    case "unavailable":
                        gaps.Add(new ExplanationGap("api_error",
                            S(check, "text") ?? "Остаток счёта списания проверить не удалось.",
                            "Не могу гарантировать, что денег на счёте хватает на этот платёж.",
                            "Проверьте остаток в кабинете перед тем, как подтверждать."));
                        break;
                }

                confirmation = new ExplanationConfirmation("PENDING",
                    $"Черновик №{S(data, "draftId")} подготовлен, полные реквизиты показаны. Платёж не отправлен и не будет отправлен без вашего явного «Подписать». Срок решения — до {expires}; молчание означает отказ.",
                    S(data, "auditId"));
                break;
            }

            case "confirmations.get_status":
            {
                var st = S(data, "status") ?? "UNKNOWN";
                status = "confirmation";
                resultText = $"статус подтверждения: {ConfirmationName(st)}";
                confirmation = ConfirmationOf(st, data);
                break;
            }

            default:
                resultText = "данные получены";
                break;
        }

        if (result.Meta?.Retries is { Count: > 0 } retries)
        {
            resultText += $" (с {retries.Count + 1}-й попытки)";
            facts.Insert(0, new ExplanationFact(RetryText(retries), source));
        }

        return new TraceStep(
            status == "confirmation" ? "confirmation" : "tool",
            tool, ActionOf(tool, args), resultText, status, requestId,
            facts, calculations, assumptions, gaps, confirmation) { CustomerResult = customerResult };
    }

    private static string? MoneyResult(JsonNode? data, string key, string currency)
    {
        if (currency.Length != 3 || !currency.All(c => c is >= 'A' and <= 'Z') ||
            !decimal.TryParse(S(data, key), NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign,
                CultureInfo.InvariantCulture, out var amount))
            return null;

        return $"{amount.ToString("N2", CultureInfo.GetCultureInfo("ru-RU"))} {currency}";
    }

    public static ExplanationConfirmation ConfirmationOf(string status, JsonNode? data)
    {
        var decidedAt = Time(S(data, "decidedAt"));
        var decisionAudit = S(data, "decisionAuditId");
        var auditNote = decisionAudit is null ? "" : $" Запись в журнале аудита: {decisionAudit}.";

        return status switch
        {
            "SIGNED" => new ExplanationConfirmation(status,
                $"Вы явно подтвердили платёж ({decidedAt}); только после этого документ №{S(data, "documentId") ?? S(data, "draftId")} был подписан и передан в банк.{auditNote}",
                decisionAudit),
            "DECLINED" => new ExplanationConfirmation(status,
                $"Вы отклонили платёж ({decidedAt}) — он не отправлен.{auditNote}", decisionAudit),
            "EXPIRED" => new ExplanationConfirmation(status,
                $"Подтверждение не получено в отведённое время — платёж не отправлен (молчание = отказ).{auditNote}", decisionAudit),
            "PENDING" => new ExplanationConfirmation(status,
                "Подтверждение ещё ждёт вашего решения; платёж не отправлен.", S(data, "requestAuditId")),
            "CANCELLED" => new ExplanationConfirmation(status,
                "Запрос подтверждения отозван (реквизиты изменились или запрошено новое подтверждение) — платёж не отправлен.", decisionAudit),
            "FAILED" => new ExplanationConfirmation(status,
                $"Вы подтвердили платёж, но банк отказал в подписи — платёж не исполнен.{auditNote}", decisionAudit),
            _ => new ExplanationConfirmation("UNKNOWN",
                $"Банк не подтвердил результат подписи. Статус уточняется; повторной подписи не будет, чтобы не списать деньги дважды.{auditNote}",
                decisionAudit)
        };
    }

    public static string ConfirmationName(string status) => status switch
    {
        "SIGNED" => "подписан",
        "DECLINED" => "отклонён вами",
        "EXPIRED" => "истёк без ответа",
        "PENDING" => "ожидает решения",
        "CANCELLED" => "отозван",
        "FAILED" => "банк отказал",
        _ => "не определён"
    };

    public static string ActionOf(string tool, JsonElement args) => tool switch
    {
        "documents.search" => $"Искал платёжные документы ({DescribeFilters(args)})",
        "documents.get" => $"Запросил документ №{Int(args, "documentId")}",
        "counterparties.find" => $"Искал контрагента ({DescribeFilters(args)})",
        "accounts.get_balance" => $"Запросил остаток по счёту {Str(args, "account")}",
        "client.get" => "Запросил профиль клиента и список счетов",
        "finance.calculate" => $"Посчитал {Str(args, "expression")}",
        "reports.forecast" => $"Построил прогноз остатка по счёту {Str(args, "account")} " + (Int(args, "days") is { } days
            ? $"на {days} дн."
            : Int(args, "months") is { } months ? $"на {months} мес." : "до конца месяца"),
        "drafts.create" => Int(args, "sourceDocumentId") is { } src
            ? $"Создал черновик платежа на основе документа №{src}"
            : "Создал черновик платежа",
        "drafts.update" => $"Обновил реквизиты черновика №{Int(args, "draftId")}",
        "documents.save" => "Сохранил реквизиты черновика",
        "drafts.cancel" => $"Отменил черновик №{Int(args, "draftId")}",
        "documents.set_favorite" => "Изменил признак «Избранное»",
        "confirmations.request_payment" => $"Показал полные реквизиты черновика №{Int(args, "draftId")} и запросил ваше подтверждение",
        "confirmations.get_status" => "Проверил, какое решение принято по подтверждению",
        _ => $"Вызвал {tool}"
    };

    public static string DescribeFilters(JsonElement args)
    {
        if (args.ValueKind != JsonValueKind.Object)
            return "без фильтров";

        var parts = new List<string>();
        if (Str(args, "counterpartyId") is { } cp) parts.Add($"контрагент {cp}");
        if (Str(args, "name") is { } name) parts.Add($"название «{name}»");
        if (Str(args, "unp") is { } unp) parts.Add($"УНП {unp}");
        if (Str(args, "query") is { } q) parts.Add($"текст «{q}»");
        if (args.TryGetProperty("period", out var period) && period.ValueKind == JsonValueKind.Object
            && period.TryGetProperty("month", out var monthNode) && monthNode.ValueKind == JsonValueKind.Number
            && monthNode.GetInt32() is >= 1 and <= 12)
        {
            var month = monthNode.GetInt32();
            var year = period.TryGetProperty("year", out var yearNode) && yearNode.ValueKind == JsonValueKind.Number
                ? yearNode.GetInt32() : (int?)null;
            parts.Add($"период {Months[month - 1]}{(year is null ? "" : " " + year)}");
        }
        var from = Str(args, "dateFrom");
        var to = Str(args, "dateTo");
        if (from is not null || to is not null) parts.Add($"период {Date(from) ?? "…"} – {Date(to) ?? "…"}");
        if (Int(args, "statusId") is { } statusId) parts.Add($"статус {statusId}");
        if (args.TryGetProperty("isFavorite", out var fav) && fav.ValueKind is JsonValueKind.True or JsonValueKind.False)
            parts.Add(fav.GetBoolean() ? "только избранные" : "без избранных");
        return parts.Count == 0 ? "без фильтров" : string.Join(", ", parts);
    }

    private static string DescribeDocument(JsonNode? d)
    {
        var parts = new List<string> { $"Документ №{S(d, "number") ?? S(d, "id")}" };
        if (S(d, "date") is { } date) parts[0] += $" от {date}";
        var amount = S(d, "amount");
        if (amount is not null) parts.Add($"{amount} {S(d, "currency")}".TrimEnd());
        var cp = d?["counterparty"];
        if (S(cp, "name") is { } name) parts.Add($"получатель {name}{(S(cp, "unp") is { } unp ? $" (УНП {unp})" : "")}");
        if (S(d, "purpose") is { } purpose) parts.Add($"назначение «{purpose}»");
        if (S(d?["status"], "name") is { } st) parts.Add($"статус «{st}»");
        return string.Join(", ", parts) + ".";
    }

    private static string DescribeDocumentRequisites(JsonNode? d)
    {
        var cp = d?["counterparty"];
        return string.Join("; ", new[]
        {
            $"сумма {S(d, "amount") ?? "—"} {S(d, "currency")}".TrimEnd(),
            $"получатель {S(cp, "name") ?? "—"}",
            $"УНП {S(cp, "unp") ?? "—"}",
            $"счёт получателя {S(cp, "account") ?? "—"}",
            $"банк {S(cp, "bank") ?? "—"} (БИК {S(cp, "bic") ?? "—"})",
            $"назначение «{S(d, "purpose") ?? "—"}»",
            $"счёт списания {S(d, "debitAccount") ?? "—"}"
        });
    }

    private static string DescribeRequisites(JsonObject? a)
    {
        string V(string key) => a?[key]?.GetValue<string>() is { Length: > 0 } v ? v : "—";
        return $"сумма {V("COMMON_COLUMNS_AMOUNT")}, получатель {V("COMMON_COLUMNS_CONTRAGENT")} (УНП {V("COMMON_COLUMNS_CONTRAGENT_IDENTIFICATION_NUMBER")}), " +
               $"счёт получателя {V("COMMON_COLUMNS_CONTRAGENT_ACCOUNT")}, назначение «{V("PAYMENT_PURPOSE")}», счёт списания {V("COMMON_COLUMNS_CUSTOMER_ACCOUNT")}";
    }

    private static JsonObject? AttributesOf(JsonNode? document)
    {
        if (document?["attributes"] is not JsonArray array)
            return null;

        var result = new JsonObject();
        foreach (var item in array)
        {
            var name = S(item, "enumName");
            if (name is not null)
                result[name] = S(item, "value");
        }
        return result;
    }

    private static List<string> Missing(JsonObject? attributes) =>
        RequiredRequisites
            .Where(r => attributes?[r.Key]?.GetValue<string>() is not { Length: > 0 })
            .Select(r => r.Value)
            .ToList();

    private static string StateName(string? state) => state switch
    {
        "DRAFT" => "«черновик» (не все реквизиты заполнены)",
        "READY" => "«готов к подписанию»",
        "AWAIT_CONFIRM" => "«ждёт подтверждения»",
        "CANCELLED" => "«отменён»",
        _ => state ?? "—"
    };

    private static string Time(string? iso) =>
        DateTimeOffset.TryParse(iso, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var t)
            ? t.ToOffset(Minsk).ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture) + " (Минск)"
            : "время не указано";

    private static string? Date(string? iso) =>
        DateTime.TryParseExact(iso, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
            ? d.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture)
            : iso;

    private static string Short(string id) => id.Length > 8 ? id[..8] : id;

    /// <summary>"Банк ответил ошибкой, запрос повторён, ответ получен" — said once, in plain words.</summary>
    public static string RetryText(IReadOnlyList<BankRetry> retries)
    {
        var first = retries[0];
        var repeats = retries.Count == 1 ? "запрос повторён автоматически" : $"запрос повторялся автоматически ({retries.Count} раза)";
        return $"Первая попытка обращения к банку завершилась ошибкой ({Reasons(retries)}); {repeats}, и банк ответил успешно. " +
               $"Данные взяты из успешного ответа ({first.Operation}).";
    }

    private static string Reasons(IReadOnlyList<BankRetry> retries) =>
        string.Join("; ", retries
            .Select(r => r.Status is { } code ? $"{code}: {r.Reason}" : r.Reason)
            .Distinct());

    private static string Attempts(int n) => n is >= 2 and <= 4 ? $"{n} попытки" : $"{n} попыток";

    internal static string? S(JsonNode? node, string key)
    {
        var value = node?[key];
        if (value is null) return null;
        if (value is JsonValue v)
        {
            if (v.TryGetValue<string>(out var s)) return string.IsNullOrWhiteSpace(s) ? null : s;
            return v.ToJsonString().Trim('"');
        }
        return null;
    }

    private static string? Str(JsonElement args, string key) =>
        args.ValueKind == JsonValueKind.Object && args.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString()
            : null;

    private static long? Int(JsonElement args, string key) =>
        args.ValueKind == JsonValueKind.Object && args.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number
            ? v.GetInt64()
            : null;
}
