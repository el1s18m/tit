# Устранение дефектов диалога ИИ-ассистента — этап 0 (P0): план реализации

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Убрать из ответов ассистента внутренние имена, коды и сырые ошибки, починить создание черновика платежа и перестать выдавать пустую выборку за отсутствие операций.

**Architecture:** Три независимых среза. Gateway получает канонические атрибуты документа (`DocumentAttributes`), серверное разрешение периода (`PeriodResolver`) и информативный конверт поиска. Agent получает `ErrorPresenter` (код → человеческий текст без подстановки сырого сообщения), усиленный `OutputGuard` и правило «одна ошибка — одно сообщение». Prompt получает запрет называть инструменты и правило пустого результата.

**Tech Stack:** .NET 10, ASP.NET Core minimal API, xUnit 2.9, `TimeProvider`, `System.Text.RegularExpressions` (source-generated), Vue 3 (только чтение, изменений нет).

**Spec:** `docs/superpowers/specs/2026-12-02-agent-dialog-defects-design.md` (§ D01–D05, D09, этап 0 из §7).

## Global Constraints

- Этап 0 закрывает D01–D05 и D09; D06–D08, D10–D14 — следующие планы, их не трогать.
- Все тексты для пользователя — по-русски, без имён инструментов, кодов ошибок, `$`-путей и латинских идентификаторов.
- `client_id` берётся только из `ToolContext`/токена; аргументы модели его не задают.
- В MCP-каталог не добавляются `sign`/`transfer`/`approve`; `ToolRegistry` остаётся ≤ 10 активных инструментов на шаг.
- Новых NuGet-пакетов нет.
- **Репозиторий грязный:** `bin/`, `obj/`, `launchSettings.json`, `appsettings.json`, `Program.cs`, `frontend/src/api.ts`, `README.MD` уже изменены локально. Коммитить только файлы, перечисленные в задаче. Никогда не `git add -A` и не `git add .`.
- Стиль коммитов — как в истории: `fix: …`, `feat: …`, `test: …`.

## Review Focus

- Канонический атрибут вне таблицы алиасов (например `COMMON_COLUMNS_DOC_REFERENCE`) проходит без изменений и не превращается в ошибку.
- Один и тот же реквизит пришёл алиасом и каноническим именем с разными значениями — детерминированная ошибка, без молчаливой перезаписи.
- `period.month` на границе года (31 декабря, январь) даёт правильный год, а не «текущий всегда».
- `period` вместе с `dateFrom`/`dateTo` — `INVALID_ARGUMENTS` до обращения к банку.
- Текст `REJECTED` от банка, содержащий enum/имя инструмента, не доходит до пользователя в сыром виде.

---

## Task 1: Канонические атрибуты документа в gateway (D09)

**Files:**
- Create: `src/Tit.ToolGateway/Drafts/DocumentAttributes.cs`
- Modify: `src/Tit.ToolGateway/Tools/DocumentWriteTools.cs:36-48`
- Test: `tests/Tit.ToolGateway.Tests/DocumentAttributesTests.cs`

**Interfaces:**
- Consumes: ничего из предыдущих задач.
- Produces:
  - `Tit.ToolGateway.Drafts.DocumentAttributes.TryNormalize(IReadOnlyDictionary<string, string?> input, out Dictionary<string, string?> normalized, out string? error) : bool`
  - Константы `Amount`, `Purpose`, `Recipient`, `Currency`, `DebitAccount` (публичные `const string`).

- [ ] **Step 1: Написать падающие тесты**

Создать `tests/Tit.ToolGateway.Tests/DocumentAttributesTests.cs`:

```csharp
using Tit.ToolGateway.Drafts;

namespace Tit.ToolGateway.Tests;

public sealed class DocumentAttributesTests
{
    [Fact]
    public void Maps_human_names_to_bank_enums()
    {
        var input = new Dictionary<string, string?>
        {
            ["amount"] = "4200.5",
            ["currency"] = "BYN",
            ["purpose"] = "Оплата по договору",
            ["recipient"] = "ООО Гамма",
            ["unp"] = "100000222",
            ["debitAccount"] = "BY02BPSB30121962750139330010"
        };

        Assert.True(DocumentAttributes.TryNormalize(input, out var normalized, out var error));
        Assert.Null(error);
        Assert.Equal("4200.50", normalized["COMMON_COLUMNS_AMOUNT"]);
        Assert.Equal("BYN", normalized["COMMON_COLUMNS_CUSTOMER_CURRENCY_CODE"]);
        Assert.Equal("Оплата по договору", normalized["PAYMENT_PURPOSE"]);
        Assert.Equal("ООО Гамма", normalized["COMMON_COLUMNS_CONTRAGENT"]);
        Assert.Equal("100000222", normalized["COMMON_COLUMNS_CONTRAGENT_IDENTIFICATION_NUMBER"]);
        Assert.Equal("BY02BPSB30121962750139330010", normalized["COMMON_COLUMNS_CUSTOMER_ACCOUNT"]);
    }

    [Fact]
    public void Keeps_canonical_names_untouched()
    {
        var input = new Dictionary<string, string?>
        {
            ["COMMON_COLUMNS_DOC_REFERENCE"] = "REF-1",
            ["COMMON_COLUMNS_AMOUNT"] = "10"
        };

        Assert.True(DocumentAttributes.TryNormalize(input, out var normalized, out _));
        Assert.Equal("REF-1", normalized["COMMON_COLUMNS_DOC_REFERENCE"]);
        Assert.Equal("10.00", normalized["COMMON_COLUMNS_AMOUNT"]);
    }

    [Fact]
    public void Rejects_alias_collision_instead_of_overwriting()
    {
        var input = new Dictionary<string, string?>
        {
            ["amount"] = "10.00",
            ["COMMON_COLUMNS_AMOUNT"] = "20.00"
        };

        Assert.False(DocumentAttributes.TryNormalize(input, out _, out var error));
        Assert.Contains("дважды", error);
    }

    [Fact]
    public void Rejects_unknown_attribute_and_names_the_allowed_ones()
    {
        var input = new Dictionary<string, string?> { ["readOnlyAmount"] = "1.00" };

        Assert.False(DocumentAttributes.TryNormalize(input, out _, out var error));
        Assert.Contains("Неизвестный реквизит", error);
        Assert.Contains("COMMON_COLUMNS_AMOUNT", error);
    }

    [Fact]
    public void Rejects_amount_that_is_not_a_positive_number()
    {
        var input = new Dictionary<string, string?> { ["amount"] = "-5" };

        Assert.False(DocumentAttributes.TryNormalize(input, out _, out var error));
        Assert.Contains("Сумма", error);
    }
}
```

- [ ] **Step 2: Убедиться, что тесты падают**

Run: `dotnet test tests/Tit.ToolGateway.Tests/Tit.ToolGateway.Tests.csproj --filter "FullyQualifiedName~DocumentAttributesTests" --nologo`
Expected: FAIL — `DocumentAttributes` не существует.

- [ ] **Step 3: Реализовать `DocumentAttributes`**

Создать `src/Tit.ToolGateway/Drafts/DocumentAttributes.cs`:
- `Canonical` — `HashSet<string>` из 18 имён, которые принимает банк (`PAYMENT_TYPE`, `PAYMENT_URGENCY`, `CHARGES_TYPE`, `COMMON_COLUMNS_*`, `PAYMENT_PURPOSE`, `CONTRAGENT_BANK_NAME`).
- `Aliases` — `Dictionary<string,string>` с `OrdinalIgnoreCase`: `amount`/`sum`/`сумма` → `Amount`; `currency`/`валюта` → `Currency`; `purpose`/`paymentPurpose`/`назначение` → `Purpose`; `recipient`/`counterparty`/`payee`/`получатель` → `Recipient`; `unp`/`recipientUnp` → `COMMON_COLUMNS_CONTRAGENT_IDENTIFICATION_NUMBER`; `recipientAccount`/`payeeAccount`/`toAccount` → `COMMON_COLUMNS_CONTRAGENT_ACCOUNT`; `bic`/`recipientBic` → `COMMON_COLUMNS_CONTRAGENT_BANK_BIC`; `bank`/`recipientBank` → `CONTRAGENT_BANK_NAME`; `country` → `COMMON_COLUMNS_CONTRAGENT_BANK_COUNTRY_CODE`; `debitAccount`/`fromAccount`/`payerAccount` → `DebitAccount`; `payerUnp` → `COMMON_COLUMNS_CUSTOMER_UNP`; `docDate`/`date` → `COMMON_COLUMNS_DOC_DATE`; `docNumber`/`number` → `COMMON_COLUMNS_DOC_NUMBER`; `paymentType` → `PAYMENT_TYPE`; `urgency` → `PAYMENT_URGENCY`; `chargesType` → `CHARGES_TYPE`.
- `TryNormalize`: обрезать ключи, найти каноническое имя или алиас; неизвестное → `error = $"Неизвестный реквизит «{key}». Допустимые: {string.Join(", ", Canonical.Order())}."`; коллизия с другим значением → `"Реквизит «{enum}» передан дважды."`; пустой набор → `"Нужен хотя бы один реквизит платежа."`.
- После сборки: если есть `Amount` — `decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out var amount) && amount > 0`, иначе ошибка `"Сумма должна быть положительным числом."`; записать `amount.ToString("F2", CultureInfo.InvariantCulture)`.

- [ ] **Step 4: Подключить в `DocumentsSaveTool`**

В `src/Tit.ToolGateway/Tools/DocumentWriteTools.cs` заменить блок `var attributes = args.GetProperty("attributes")...` и проверку `Count == 0` на:

```csharp
var raw = args.GetProperty("attributes")
    .EnumerateObject()
    .ToDictionary(
        p => p.Name,
        p => p.Value.ValueKind == JsonValueKind.Null ? null : p.Value.GetString(),
        StringComparer.Ordinal);

if (!DocumentAttributes.TryNormalize(raw, out var attributes, out var error))
    return Fail("INVALID_ARGUMENTS", error!, false, meta);
```

- [ ] **Step 5: Добавить интеграционный тест тулзы**

В тот же файл `DocumentAttributesTests.cs`:

```csharp
[Fact]
public async Task Save_tool_creates_a_draft_from_human_attribute_names()
{
    var fake = new FakeBankApiClient();
    var tool = new Tit.ToolGateway.Tools.DocumentsSaveTool(fake, new Tit.ToolGateway.Drafts.DraftStore());

    var result = await tool.InvokeAsync(
        FakeBankApiClient.Context(),
        FakeBankApiClient.Json("""{"attributes":{"amount":"4200.00","purpose":"Оплата по договору","recipient":"ООО Гамма"}}"""),
        default);

    Assert.True(result.Ok);
    Assert.Equal("4200.00", fake.LastPatch!["COMMON_COLUMNS_AMOUNT"]);
    Assert.Equal("Оплата по договору", fake.LastPatch["PAYMENT_PURPOSE"]);
    Assert.Equal("ООО Гамма", fake.LastPatch["COMMON_COLUMNS_CONTRAGENT"]);
}

[Fact]
public async Task Save_tool_rejects_unknown_attribute_before_the_bank()
{
    var fake = new FakeBankApiClient();
    var tool = new Tit.ToolGateway.Tools.DocumentsSaveTool(fake, new Tit.ToolGateway.Drafts.DraftStore());

    var result = await tool.InvokeAsync(
        FakeBankApiClient.Context(),
        FakeBankApiClient.Json("""{"attributes":{"amount":"4200.00","readOnlyAmount":"1.00"}}"""),
        default);

    Assert.False(result.Ok);
    Assert.Equal("INVALID_ARGUMENTS", result.Error!.Code);
    Assert.Null(fake.LastPatch);
}
```

- [ ] **Step 6: Прогнать тесты**

Run: `dotnet test tests/Tit.ToolGateway.Tests/Tit.ToolGateway.Tests.csproj --filter "FullyQualifiedName~DocumentAttributesTests|FullyQualifiedName~McpToolsTests" --nologo`
Expected: PASS, существующие `Save_*` тесты тоже зелёные (канонические имена проходят как есть).

- [ ] **Step 7: Коммит**

```bash
git add src/Tit.ToolGateway/Drafts/DocumentAttributes.cs src/Tit.ToolGateway/Tools/DocumentWriteTools.cs tests/Tit.ToolGateway.Tests/DocumentAttributesTests.cs
git commit -m "fix: map human attribute names to bank document enums"
```

---

## Task 2: Серверное разрешение месяца в `documents.search` (D04)

**Files:**
- Create: `src/Tit.ToolGateway/Cabinet/PeriodResolver.cs`
- Modify: `src/Tit.ToolGateway/Tools/DocumentTools.cs:14-55`
- Test: `tests/Tit.ToolGateway.Tests/PeriodResolverTests.cs`, `tests/Tit.ToolGateway.Tests/ReadToolsTests.cs`

**Interfaces:**
- Consumes: `CabinetService`, `DocumentQuery` (без изменений).
- Produces:
  - `Tit.ToolGateway.Cabinet.ResolvedPeriod(string From, string To, string Label)`
  - `Tit.ToolGateway.Cabinet.PeriodResolver.TryResolveMonth(int month, int? year, DateOnly today, out ResolvedPeriod period, out string? error) : bool`
  - Конструктор `DocumentSearchTool(CabinetService cabinet, TimeProvider? clock = null)`.

- [ ] **Step 1: Написать падающие тесты `PeriodResolver`**

Создать `tests/Tit.ToolGateway.Tests/PeriodResolverTests.cs`:

```csharp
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
```

- [ ] **Step 2: Убедиться, что тесты падают**

Run: `dotnet test tests/Tit.ToolGateway.Tests/Tit.ToolGateway.Tests.csproj --filter "FullyQualifiedName~PeriodResolverTests" --nologo`
Expected: FAIL — `PeriodResolver` не существует.

- [ ] **Step 3: Реализовать `PeriodResolver`**

Создать `src/Tit.ToolGateway/Cabinet/PeriodResolver.cs`:
- `Months = ["январь", "февраль", …, "декабрь"]`.
- `TryResolveMonth`: `month is < 1 or > 12` → `error = "Месяц должен быть от 1 до 12."`; `year` по умолчанию `month > today.Month ? today.Year - 1 : today.Year`; `From = new DateOnly(y, month, 1).ToString("yyyy-MM-dd")`, `To = new DateOnly(y, month, DaysInMonth(y, month)).ToString("yyyy-MM-dd")`, `Label = $"{Months[month - 1]} {y}"`.

- [ ] **Step 4: Расширить схему и выполнение `DocumentSearchTool`**

В `DocumentTools.cs`:
- В `InputSchema` добавить:

```json
"period": {
  "type": "object",
  "properties": {
    "month": { "type": "integer", "minimum": 1, "maximum": 12 },
    "year": { "type": "integer", "minimum": 2000, "maximum": 2100 }
  },
  "required": ["month"],
  "additionalProperties": false
}
```
- Конструктор: `public sealed class DocumentSearchTool(CabinetService cabinet, TimeProvider? clock = null) : ToolBase` и поле `private readonly TimeProvider _clock = clock ?? TimeProvider.System;`.
- В `ExecuteAsync` после чтения `dateFrom`/`dateTo`:

```csharp
ResolvedPeriod? period = null;
if (args.TryGetProperty("period", out var periodArg))
{
    if (dateFrom is not null || dateTo is not null)
        return Fail("INVALID_ARGUMENTS",
            "Укажите либо period, либо dateFrom/dateTo, но не оба.", false, meta);

    var today = DateOnly.FromDateTime(_clock.GetLocalNow().DateTime);
    var year = periodArg.TryGetProperty("year", out var y) ? y.GetInt32() : (int?)null;
    if (!PeriodResolver.TryResolveMonth(periodArg.GetProperty("month").GetInt32(), year, today,
            out period, out var periodError))
        return Fail("INVALID_ARGUMENTS", periodError!, false, meta);

    dateFrom = period.From;
    dateTo = period.To;
}
```

- [ ] **Step 5: Добавить тесты тулзы**

В `tests/Tit.ToolGateway.Tests/ReadToolsTests.cs` добавить вложенный `FixedClock` и два теста:

```csharp
private sealed class FixedClock(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now;
    public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
}

[Fact]
public async Task SearchDocuments_resolves_month_with_the_server_clock()
{
    var tool = new DocumentSearchTool(new CabinetService(_fake),
        new FixedClock(new DateTimeOffset(2026, 12, 2, 9, 0, 0, TimeSpan.Zero)));

    var result = await tool.InvokeAsync(_ctx.Create(),
        FakeBankApiClient.Json("""{"period":{"month":11}}"""), default);

    Assert.True(result.Ok);
    Assert.Equal("2026-11-01", _fake.LastQuery!.DateFrom);
    Assert.Equal("2026-11-30", _fake.LastQuery.DateTo);
}

[Fact]
public async Task SearchDocuments_rejects_period_together_with_dates()
{
    var tool = new DocumentSearchTool(new CabinetService(_fake));

    var result = await tool.InvokeAsync(_ctx.Create(),
        FakeBankApiClient.Json("""{"period":{"month":11},"dateFrom":"2026-11-01"}"""), default);

    Assert.False(result.Ok);
    Assert.Equal("INVALID_ARGUMENTS", result.Error!.Code);
    Assert.Null(_fake.LastQuery);
}
```

- [ ] **Step 6: Прогнать тесты**

Run: `dotnet test tests/Tit.ToolGateway.Tests/Tit.ToolGateway.Tests.csproj --filter "FullyQualifiedName~PeriodResolverTests|FullyQualifiedName~ReadToolsTests" --nologo`
Expected: PASS.

- [ ] **Step 7: Коммит**

```bash
git add src/Tit.ToolGateway/Cabinet/PeriodResolver.cs src/Tit.ToolGateway/Tools/DocumentTools.cs tests/Tit.ToolGateway.Tests/PeriodResolverTests.cs tests/Tit.ToolGateway.Tests/ReadToolsTests.cs
git commit -m "fix: resolve relative month in documents.search on the server"
```

---

## Task 3: Конверт поиска: период, фильтры, усечение (D05)

**Files:**
- Modify: `src/Tit.ToolGateway/Tools/DocumentTools.cs:33-55`
- Modify: `src/Tit.Agent/Explain/ResultInterpreter.cs:377-394`
- Test: `tests/Tit.ToolGateway.Tests/ReadToolsTests.cs`, `tests/Tit.Agent.Tests/ExplainTests.cs`

**Interfaces:**
- Consumes: `ResolvedPeriod` из Task 2.
- Produces: `documents.search` возвращает `{ items, count, truncated, period: { from, to, label } | null, filters: { docType, statusId, isFavorite, query, counterpartyId } }`.

- [ ] **Step 1: Написать падающий тест конверта**

В `ReadToolsTests.cs`:

```csharp
[Fact]
public async Task SearchDocuments_reports_period_and_truncation()
{
    _fake.Documents.Add(FakeBankApiClient.Document(1, "100.00"));
    _fake.Documents.Add(FakeBankApiClient.Document(2, "200.00"));

    var tool = new DocumentSearchTool(new CabinetService(_fake),
        new FixedClock(new DateTimeOffset(2026, 12, 2, 9, 0, 0, TimeSpan.Zero)));

    var result = await tool.InvokeAsync(_ctx.Create(),
        FakeBankApiClient.Json("""{"period":{"month":11},"limit":1}"""), default);

    Assert.True(result.Ok);
    Assert.Equal("ноябрь 2026", result.Data!["period"]!["label"]!.GetValue<string>());
    Assert.True(result.Data["truncated"]!.GetValue<bool>());
    Assert.Equal(1, result.Data["count"]!.GetValue<int>());
}
```

- [ ] **Step 2: Тест на «период в объяснении»**

В `tests/Tit.Agent.Tests/ExplainTests.cs`:

```csharp
[Fact]
public void Describe_filters_names_the_resolved_period()
{
    using var json = System.Text.Json.JsonDocument.Parse("""{"period":{"month":11,"year":2026}}""");
    var text = Tit.Agent.Explain.ResultInterpreter.DescribeFilters(json.RootElement);
    Assert.Contains("ноябрь 2026", text);
}
```

- [ ] **Step 3: Убедиться, что тесты падают**

Run: `dotnet test tests/Tit.ToolGateway.Tests/Tit.ToolGateway.Tests.csproj --filter "FullyQualifiedName~SearchDocuments_reports_period" --nologo`
Expected: FAIL — `period` в конверте нет, `DescribeFilters` не знает про `period`.

- [ ] **Step 4: Реализовать конверт**

В `DocumentTools.cs` заменить `return Ok(new { items, count = items.Length }, meta);` на:

```csharp
return Ok(new
{
    items,
    count = items.Length,
    truncated = items.Length >= limit,
    period,
    filters = new { docType, statusId, isFavorite, query, counterpartyId }
}, meta);
```

где `limit` — уже заклампленное значение (`Math.Clamp(limit, 1, 100)` вынести в переменную).

- [ ] **Step 5: Научить `ResultInterpreter` периоду**

В `ResultInterpreter.cs`: добавить `private static readonly string[] Months = ["январь", …, "декабрь"];` и в `DescribeFilters` перед проверкой `dateFrom/dateTo`:

```csharp
if (args.TryGetProperty("period", out var period) && period.ValueKind == JsonValueKind.Object
    && period.TryGetProperty("month", out var monthNode) && monthNode.ValueKind == JsonValueKind.Number
    && monthNode.GetInt32() is >= 1 and <= 12)
{
    var month = monthNode.GetInt32();
    var year = period.TryGetProperty("year", out var yearNode) && yearNode.ValueKind == JsonValueKind.Number
        ? yearNode.GetInt32() : (int?)null;
    parts.Add($"период {Months[month - 1]}{(year is null ? "" : " " + year)}");
}
```

- [ ] **Step 6: Прогнать тесты**

Run: `dotnet test tests/Tit.ToolGateway.Tests/Tit.ToolGateway.Tests.csproj --filter "FullyQualifiedName~ReadToolsTests" --nologo`
Run: `dotnet test tests/Tit.Agent.Tests/Tit.Agent.Tests.csproj --filter "FullyQualifiedName~ExplainTests" --nologo`
Expected: PASS.

- [ ] **Step 7: Коммит**

```bash
git add src/Tit.ToolGateway/Tools/DocumentTools.cs src/Tit.Agent/Explain/ResultInterpreter.cs tests/Tit.ToolGateway.Tests/ReadToolsTests.cs tests/Tit.Agent.Tests/ExplainTests.cs
git commit -m "feat: return period, filters and truncation from documents.search"
```

---

## Task 4: `ErrorPresenter` — понятные ошибки без кодов и JSONPath (D02, часть D13)

**Files:**
- Create: `src/Tit.Agent/Explain/ErrorPresenter.cs`
- Delete: `src/Tit.Agent/Explain/ErrorExplainer.cs`
- Modify: `src/Tit.Agent/Llm/ToolLoop.cs:233-242, 276-286, 331-344`
- Modify: `src/Tit.Agent/Explain/ResultInterpreter.cs:35-52`
- Test: `tests/Tit.Agent.Tests/ErrorPresenterTests.cs`

**Interfaces:**
- Consumes: `ToolError(string Code, string Message, bool Retryable)`, `ExplanationGap(string Kind, string What, string Impact, string? Suggestion)`.
- Produces:
  - `Tit.Agent.Explain.ErrorPresenter.Purpose(string? tool) : string`
  - `Tit.Agent.Explain.ErrorPresenter.Message(string? tool, ToolError error) : string`
  - `Tit.Agent.Explain.ErrorPresenter.Gap(string? tool, ToolError error) : ExplanationGap`
  - `Tit.Agent.Explain.ErrorPresenter.Describe(string? tool, ToolError error) : (string Cause, string? Suggestion)`

- [ ] **Step 1: Написать падающие тесты**

Создать `tests/Tit.Agent.Tests/ErrorPresenterTests.cs`:

```csharp
using Tit.Agent.Explain;
using Tit.ToolContracts;

namespace Tit.Agent.Tests;

public sealed class ErrorPresenterTests
{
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
```

- [ ] **Step 2: Убедиться, что тесты падают**

Run: `dotnet test tests/Tit.Agent.Tests/Tit.Agent.Tests.csproj --filter "FullyQualifiedName~ErrorPresenterTests" --nologo`
Expected: FAIL — `ErrorPresenter` не существует.

- [ ] **Step 3: Реализовать `ErrorPresenter`**

Перенести таблицы `Purpose`/`Consequence` из `ErrorExplainer` без изменений, затем переписать `Cause`:
- `INVALID_ARGUMENTS` → `("в запросе не хватило или не подошли параметры", "Уточните период, счёт, контрагента или сумму.")` — **`error.Message` не подставлять**.
- `BANK_ERROR`/`INTERNAL_ERROR` → `("банк вернул внутреннюю ошибку (сбой на стороне банка, а не в вашем запросе)", "Повторите через минуту; данные в кабинете не изменились.")`.
- `EMPTY_RESULT`/`INVALID_RESULT` → `("сервис вернул ответ непонятного формата", "Повторите запрос.")`.
- `REJECTED` → `($"банк отклонил данные как некорректные: {error.Message}", "Исправьте указанное значение и повторите.")` — сообщение банка русское и предметное, его оставляем.
- `AMOUNT_CONFLICT`, `DRAFT_INCOMPLETE`, `INVALID_STATE` → `(error.Message, …)` как было.
- `TOOL_NOT_ALLOWED`/`STEP_NOT_ALLOWED`/`POLICY_DENIED` → без `error.Message` (там имя инструмента): `("это действие недоступно на текущем шаге", "Сначала завершите текущий шаг.")`.
- `default` → `("не удалось выполнить действие", "Повторите запрос или уточните данные.")` — без `error.Message`.
- `Purpose(null)` и `Purpose(неизвестное имя)` → `"выполнить действие"`, без подстановки имени инструмента.

`Gap`: `What = $"Не удалось {Purpose(tool)}: {cause}."`, `Kind` — как раньше, **без `(код …)`**.
`Message`: `$"Не удалось {Purpose(tool)}: {cause}. {Consequence(tool)}" + (suggestion is null ? "" : " " + suggestion)`.

- [ ] **Step 4: Заменить вызовы и удалить старый класс**

В `ToolLoop.cs`:
- `ErrorExplainer.Cause(...).Suggestion` → `ErrorPresenter.Describe(null, refusal).Suggestion`;
- `ErrorExplainer.Gap(...)` → `ErrorPresenter.Gap(...)`;
- `ErrorExplainer.UserMessage(...)` → `ErrorPresenter.Message(...)`;
- `ErrorExplainer.Cause(error).Cause` → `ErrorPresenter.Describe(what, error).Cause`.

В `ResultInterpreter.cs`: `ErrorExplainer.Gap` → `ErrorPresenter.Gap`, `ErrorExplainer.Cause(error).Cause` → `ErrorPresenter.Describe(tool, error).Cause`.

Удалить файл: `git rm src/Tit.Agent/Explain/ErrorExplainer.cs`.

- [ ] **Step 5: Прогнать тесты**

Run: `dotnet test tests/Tit.Agent.Tests/Tit.Agent.Tests.csproj --filter "FullyQualifiedName~ErrorPresenterTests|FullyQualifiedName~ExplainTests|FullyQualifiedName~ToolLoopTests" --nologo`
Expected: PASS.

- [ ] **Step 6: Коммит**

```bash
git add src/Tit.Agent/Explain/ErrorPresenter.cs src/Tit.Agent/Explain/ResultInterpreter.cs src/Tit.Agent/Llm/ToolLoop.cs tests/Tit.Agent.Tests/ErrorPresenterTests.cs
git commit -m "fix: present tool errors in plain Russian without codes or JSON paths"
```

---

## Task 5: `OutputGuard` v2 — фильтр технических токенов (D01)

**Files:**
- Modify: `src/Tit.Agent/Guard/OutputGuard.cs`
- Test: `tests/Tit.Agent.Tests/OutputGuardTests.cs`

**Interfaces:**
- Consumes: ничего.
- Produces: `OutputGuard.Sanitize(string) : string` (поведение расширено, сигнатура та же).

- [ ] **Step 1: Написать падающие тесты**

Создать `tests/Tit.Agent.Tests/OutputGuardTests.cs`:

```csharp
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
```

- [ ] **Step 2: Убедиться, что тесты падают**

Run: `dotnet test tests/Tit.Agent.Tests/Tit.Agent.Tests.csproj --filter "FullyQualifiedName~OutputGuardTests" --nologo`
Expected: FAIL на первых трёх тестах, PASS на «деньги/даты».

- [ ] **Step 3: Расширить `OutputGuard`**

Добавить source-generated regex:
- `ToolName`: `(?i)\b(client|counterparties|accounts|documents|drafts|finance|reports|confirmations)\.[a-z][a-z0-9_]*\b`
- `JsonPath`: `\$(\.[A-Za-z_][A-Za-z0-9_]*|\[\d+\])+`
- `EnumName`: `\b[A-Z][A-Z0-9]*(?:_[A-Z0-9]+)+\b`
- `ErrorCode`: `\b(BANK_ERROR|BANK_UNAUTHORIZED|INVALID_ARGUMENTS|INVALID_AMOUNT|AMOUNT_CONFLICT|DRAFT_INCOMPLETE|DRAFT_NOT_FOUND|INVALID_STATE|TOOL_NOT_ALLOWED|STEP_NOT_ALLOWED|TOOL_NOT_EXPOSED|POLICY_DENIED|GATEWAY_UNAVAILABLE|MODEL_UNAVAILABLE|EMPTY_RESULT|INVALID_RESULT|INTERNAL_ERROR)\b`
- `Spaces`: `[ \t]{2,}`

Порядок в `Sanitize` (после существующих замен Bearer/JWT/ServiceField): `ToolName` → `""`; `JsonPath` → `"параметр"`; `EnumName` → `""`; `ErrorCode` → `""`; пустые обратные кавычки `` `\s*` `` → `""`; `Spaces` → `" "`.

- [ ] **Step 4: Прогнать тесты**

Run: `dotnet test tests/Tit.Agent.Tests/Tit.Agent.Tests.csproj --filter "FullyQualifiedName~OutputGuardTests|FullyQualifiedName~DefenseTests" --nologo`
Expected: PASS, включая старый тест про Bearer/JWT.

- [ ] **Step 5: Коммит**

```bash
git add src/Tit.Agent/Guard/OutputGuard.cs tests/Tit.Agent.Tests/OutputGuardTests.cs
git commit -m "fix: strip tool names, error codes and JSON paths from chat output"
```

---

## Task 6: Одна ошибка — одно сообщение (D03)

**Files:**
- Modify: `src/Tit.Agent/Llm/ToolLoop.cs:276-287`
- Test: `tests/Tit.Agent.Tests/ToolLoopTests.cs`

**Interfaces:**
- Consumes: `ErrorPresenter.Message` из Task 4.
- Produces: после ошибки инструмента ход завершается; модель не вызывается повторно в этом ходе.

- [ ] **Step 1: Написать падающий тест**

В `tests/Tit.Agent.Tests/ToolLoopTests.cs` добавить фейки и тест:

```csharp
internal sealed class FailingToolClient : IMcpToolClient
{
    public Task<IReadOnlyList<ToolDescriptor>> ListToolsAsync(
        string token, string sessionId, string step, CancellationToken ct) =>
        Task.FromResult(TestCatalog.Tools);

    public Task<ToolResult> CallAsync(
        string name, JsonElement args, string token, string sessionId, string step,
        CancellationToken ct) =>
        Task.FromResult(ToolResult.FailResult(
            "BANK_ERROR", "Неизвестный или read-only атрибут amount", false,
            ToolMeta.Create("test")));
}

internal sealed class CountingModel : IChatModel
{
    public int Calls { get; private set; }

    public Task<ChatResponse> CompleteAsync(ChatRequest request, CancellationToken ct)
    {
        Calls++;
        return Task.FromResult(Calls == 1
            ? new ChatResponse(null,
                [new ToolCall("c1", "documents.search", JsonDocument.Parse("{}").RootElement.Clone())])
            : new ChatResponse("Инструмент documents.search вернул ошибку. " +
                               "Параметр $.limit: above maximum 100 (BANK_ERROR).", null));
    }
}

[Fact]
public async Task Tool_failure_produces_one_message_and_no_model_paraphrase()
{
    var model = new CountingModel();
    var result = await Loop(model, new FailingToolClient()).RunAsync(S, "покажи платежи", default);

    Assert.Equal(1, model.Calls);
    var block = Assert.Single(result.Blocks);
    Assert.Equal("error", block.Type);
    Assert.DoesNotContain("amount", block.Error!.Message);
}
```

- [ ] **Step 2: Убедиться, что тест падает**

Run: `dotnet test tests/Tit.Agent.Tests/Tit.Agent.Tests.csproj --filter "FullyQualifiedName~Tool_failure_produces_one_message" --nologo`
Expected: FAIL — модель вызывается второй раз, блоков два.

- [ ] **Step 3: Остановить ход после ошибки**

В `ToolLoop.cs` в ветке `if (!result.Ok)`: после добавления `error`-блока и tool-сообщения заменить `continue;` на `return false;`. Комментарий:

```csharp
// The user has already been told what failed; letting the model retell it created
// a second, differently-worded error message (see S1/S8 in the design doc).
return false;
```

- [ ] **Step 4: Прогнать весь набор агента**

Run: `dotnet test tests/Tit.Agent.Tests/Tit.Agent.Tests.csproj --nologo`
Expected: PASS. Если `FaultTests`/`DemoScenariosTests` ожидали продолжение после ошибки — разобрать падение: поведение изменилось осознанно, тест обновить под «одно сообщение», а не откатывать код.

- [ ] **Step 5: Коммит**

```bash
git add src/Tit.Agent/Llm/ToolLoop.cs tests/Tit.Agent.Tests/ToolLoopTests.cs
git commit -m "fix: stop the turn after a tool error instead of retelling it"
```

---

## Task 7: Правила промпта: без внутренних имён, пустой результат, текущая дата (D01, D04, D05)

**Files:**
- Modify: `src/Tit.Agent/Prompt/SystemPromptBuilder.cs:12-33, 40-43`
- Test: `tests/Tit.Agent.Tests/ToolLoopTests.cs`

**Interfaces:**
- Consumes: `PromptContext` (без изменений).
- Produces: `SystemPromptBuilder.Build` содержит три новых правила и строку `Сегодня:`.

- [ ] **Step 1: Написать падающие тесты**

В `ToolLoopTests.cs`:

```csharp
[Fact]
public void Prompt_forbids_internal_names_in_answers()
{
    var prompt = SystemPromptBuilder.Build(Ctx());
    Assert.Contains("Не называй инструменты", prompt);
    Assert.Contains("коды ошибок", prompt);
}

[Fact]
public void Prompt_explains_what_an_empty_result_means()
{
    var prompt = SystemPromptBuilder.Build(Ctx());
    Assert.Contains("ничего не нашлось", prompt);
    Assert.Contains("Не утверждай, что операций не было", prompt);
}

[Fact]
public void Prompt_states_today()
{
    var prompt = SystemPromptBuilder.Build(Ctx());
    Assert.Matches(@"Сегодня: \d{2}\.\d{2}\.\d{4}", prompt);
}
```

- [ ] **Step 2: Убедиться, что тесты падают**

Run: `dotnet test tests/Tit.Agent.Tests/Tit.Agent.Tests.csproj --filter "FullyQualifiedName~Prompt_" --nologo`
Expected: FAIL — правил и даты нет.

- [ ] **Step 3: Дополнить `Core` и состояние**

В `SystemPromptBuilder.cs` после правила про токены добавить:

```
- Не называй инструменты, API, адреса сервисов, коды ошибок и имена полей. Говори о действии:
  «проверю», «подготовлю черновик», «не удалось получить данные».
- Пустой результат поиска означает «по этому фильтру ничего не нашлось». Не утверждай, что
  операций не было: назови период и предложи расширить условия.
```

В блок `## Текущее состояние` добавить первой строкой:
`builder.AppendLine($"- Сегодня: {DateTime.Now.ToString("dd.MM.yyyy", System.Globalization.CultureInfo.InvariantCulture)}");`

- [ ] **Step 4: Прогнать тесты**

Run: `dotnet test tests/Tit.Agent.Tests/Tit.Agent.Tests.csproj --filter "FullyQualifiedName~ToolLoopTests" --nologo`
Expected: PASS, включая `Prompt_passes_only_active_tools` (имена инструментов в списке остаются).

- [ ] **Step 5: Коммит**

```bash
git add src/Tit.Agent/Prompt/SystemPromptBuilder.cs tests/Tit.Agent.Tests/ToolLoopTests.cs
git commit -m "fix: tell the model not to expose internals and how to phrase empty results"
```

---

## Task 8: Сквозная приёмка S1/S2/S7 и регрессия

**Files:**
- Create: `tests/Tit.Agent.Tests/DialogDefectScenariosTests.cs`
- Modify: `tests/Tit.Agent.Tests/FullStackTests.cs` (новый скриптовый модель + фабрика)
- Test: оба файла.

**Interfaces:**
- Consumes: `OutputGuard`, `ErrorPresenter` (Tasks 4–5), `documents.save` с алиасами (Task 1).
- Produces: регрессионные тесты, воспроизводящие скриншоты.

- [ ] **Step 1: Написать сценарные тесты S1/S7/S11**

Создать `tests/Tit.Agent.Tests/DialogDefectScenariosTests.cs`:

```csharp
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
```

- [ ] **Step 2: Убедиться, что тесты проходят**

Run: `dotnet test tests/Tit.Agent.Tests/Tit.Agent.Tests.csproj --filter "FullyQualifiedName~DialogDefectScenariosTests" --nologo`
Expected: PASS (если нет — вернуться к Task 4/5/7, тест указывает дефект).

- [ ] **Step 3: Добавить сквозной S7-сценарий в `FullStackTests`**

В `FullStackTests.cs` добавить поле и фабрику по образцу `_offline`:

```csharp
private readonly WebApplicationFactory<Tit.Agent.Program> _human;

// в конструкторе, после _offline:
_human = new WebApplicationFactory<Tit.Agent.Program>().WithWebHostBuilder(b =>
{
    b.ConfigureTestServices(services =>
    {
        services.RemoveAll<IChatModel>();
        services.AddSingleton<IChatModel, HumanAttributeNamesModel>();
        services.AddHttpClient("gateway", http => http.BaseAddress = gatewayBase)
            .ConfigurePrimaryHttpMessageHandler(() => _gateway.Server.CreateHandler());
    });
});

private sealed class HumanAttributeNamesModel : IChatModel
{
    private int _round;

    public Task<ChatResponse> CompleteAsync(ChatRequest request, CancellationToken ct)
    {
        var last = request.Messages[^1];
        if (last.Role == "user") _round = 0;
        _round++;

        return _round == 1
            ? Task.FromResult(ScriptModel.Call("documents.save", new
            {
                attributes = new Dictionary<string, string?>
                {
                    ["amount"] = "4200.00",
                    ["currency"] = "BYN",
                    ["purpose"] = "Оплата по договору",
                    ["recipient"] = "ООО Гамма",
                    ["unp"] = "100000222",
                    ["recipientAccount"] = "BY00BPSB30121962750139330088",
                    ["bic"] = "BPSBBY2X",
                    ["debitAccount"] = DemoBank.Account,
                    ["docDate"] = "02.12.2026"
                }
            }))
            : Task.FromResult(ScriptModel.Say("Черновик платежа подготовлен. Проверьте реквизиты."));
    }
}

private async Task<JsonNode> Human(string text, string session = "human")
{
    var response = await Authorized(_human.CreateClient())
        .PostAsJsonAsync($"/api/agent/v1/sessions/{session}/messages", new { text });
    response.EnsureSuccessStatusCode();
    return JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
}

[Fact]
public async Task Human_attribute_names_create_a_real_draft_through_bank_and_gateway()
{
    var reply = await Human("Переведи 4200 BYN ООО Гамма");

    var draft = Block(reply, "draft")["draft"]!;
    Assert.Equal("4200.00", draft["document"]!["amount"]!.GetValue<string>());
    Assert.Equal("ООО Гамма", draft["document"]!["counterparty"]!["name"]!.GetValue<string>());

    var text = Text(reply);
    Assert.DoesNotContain("read-only", text);
    Assert.DoesNotContain("BANK_ERROR", text);
}
```

Если `ScriptModel` в этом файле недоступен — использовать существующий способ вызова из `PaymentFlowModel` (`ScriptModel.Call`/`ScriptModel.Say`); если его нет, добавить локальные приватные хелперы, возвращающие `ChatResponse` с `ToolCall`.

- [ ] **Step 4: Прогнать полный набор**

Run: `dotnet test Tit.sln --nologo`
Expected: PASS.

- [ ] **Step 5: Ручная проверка на стенде**

1. `start-all.cmd`.
2. Повторить S1 («посчитай все документы»): нет `documents.search`, нет `$.limit`, одно сообщение.
3. S2 («кому я переводил деньги в ноябре»): период ноябрь текущего года; пусто → «по этому фильтру ничего не нашлось».
4. S7 («переведи 4200 BYN Гамме»): черновик создаётся, реквизиты полные, без `BANK_ERROR`.
5. S11 («почему так?»): без кодов и `$`-путей.

- [ ] **Step 6: Коммит**

```bash
git add tests/Tit.Agent.Tests/DialogDefectScenariosTests.cs tests/Tit.Agent.Tests/FullStackTests.cs
git commit -m "test: cover P0 dialog defects end to end"
```

---

## Что остаётся за рамками этого плана

- D08 (нормализация аргументов, резолв «счет2», `plannedPayments` items) — Task 1 этапа 1.
- D06 (пагинация, `total`), D07 (списки контрагентов/счетов), D10–D14 — следующие планы.
- Пост-валидатор ответа с повторной генерацией: в этапе 0 `OutputGuard` достаточно; если после ручной проверки останутся утечки, добавляется отдельной задачей.
