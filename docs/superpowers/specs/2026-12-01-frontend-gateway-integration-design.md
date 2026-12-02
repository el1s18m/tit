# Связка frontend ↔ gateway ↔ agent ↔ bank — дизайн

> Дата: 2026-12-01
> Статус: на согласовании.
> Затрагивает: `frontend/src`, `src/Tit.ToolGateway`, `src/Tit.Agent`, `src/Tit.BankMock`.

## 1. Зачем

Сейчас кабинет полностью автономен: данные берутся из `frontend/src/fixtures`, правки
живут в `localStorage`, помощник отвечает регулярками из `mock.ts`. Бэкенды при этом
работают, но не связаны с UI. Нужно, чтобы кабинет и чат жили на реальных данных,
не нарушая границ v2.

Главное требование заказчика:

> Кабинет НЕ общается с банком напрямую. Agent — обвязка агента, ToolGateway —
> инструменты агента и личного кабинета. Агент работает с gateway по MCP. При ручной
> работе кабинет общается с gateway; в чате — через агента, который вызывает тулзы
> gateway.

## 2. Целевая схема

```
frontend: кабинет ──REST+client JWT──► Tit.ToolGateway ──HTTP+bank JWT──► Tit.BankMock
frontend: чат     ──REST+client JWT──► Tit.Agent ──MCP+client JWT──► Tit.ToolGateway ──► Tit.BankMock
frontend: подтверждение ──REST+client JWT──► Tit.ToolGateway (confirm endpoint)
```

- Банк видит только gateway.
- Клиент (браузер) никогда не получает банковский JWT и не знает адрес банка.
- Банковский JWT живёт только внутри gateway (`BankTokenService`).
- Агент не имеет маршрута в банк и не хранит банковских кредов.
- Единственная точка, где рождается и гасится необратимая подпись, — gateway.
  В MCP-каталоге инструмента подписи нет; ручная подпись кабинета — отдельный
  человеческий HTTP-эндпоинт.

## 3. Границы и инварианты

1. `client_id`/`sub` берутся только из проверенного client-токена; из тела, query
   или аргументов модели — никогда.
2. `sign`/`transfer`/`approve` отсутствуют в MCP-каталоге. Тест
   `Registry_has_no_irreversible_tool` остаётся зелёным.
3. Кабинет не ходит на `http://localhost:5080` и не импортирует `Tit.Bank.*`
   во фронтенде.
4. Данные кабинета и данные агента — один и тот же `DocumentView`/`DraftView`
   (см. §7), чтобы UI рисовал их одинаково и не расходился.
5. Ошибки банка превращаются в понятный конверт, а не в стектрейс.
6. Все ручные действия, меняющие данные, идут через gateway и попадают в его лог.

## 4. Рассмотренные варианты

### 4.1. Форма cabinet API

**A. Курируемый REST-фасад в gateway — выбрано.** Явные эндпоинты под экраны:
`dashboard`, `documents`, `documents/{id}`, `documents/{id}/sign` и т. д. Внутри —
`IBankApiClient`, поверх — policy по токену. MCP-каталог не меняется, браузер не
знает про MCP. Больше кода на маппинг, зато сохраняется граница и аудит.

**B. Браузер сам ходит в MCP gateway.** Отклонено: MCP-клиент в браузере, инструменты
заточены под модель (`documents.search` без GUI-фильтров, `sign` нет), стриминг и
CORS сложнее.

**C. Прозрачный прокси `/api/gateway/v1/bank/*`.** Отклонено: gateway превращается в
тупой reverse proxy, теряется смысл policy-слоя.

### 4.2. Аутентификация клиента

**A. Gateway — точка аутентификации, выдаёт client JWT; банковский JWT минтит сам —
выбрано.** Клиент логинится в gateway (dev-stand), получает токен с `client_id`.
Gateway проверяет его на cabinet/MCP/confirm, а для похода в банк достаёт из
`BankTokenService` банковский токен этого же клиента. Клиент банковского токена не
видит.

**B. Клиент получает банковский JWT напрямую из мока.** Отклонено: кабинет тогда
ходит в банк и держит банковский токен, что прямо запрещено.

**C. Статический токен в конфиге фронта.** Отклонено: истекает, не привязан к
выбранной организации, неудобно демонстрировать.

## 5. Аутентификация и токены

### 5.1. Client JWT (браузер ↔ gateway ↔ agent)

- `POST /api/gateway/v1/auth/dev-login` body
  `{ "clientId": 2000000020, "postId": 1100000025, "certSerial": "4A1B2C3D4E5F6789" }`
  — только при `Gateway:DevAuth:Enabled=true` (Development). `postId` и `certSerial`
  необязательны и по умолчанию берут те же значения, что у мока.
- Gateway проверяет, что клиент существует (`GET /api/v1/clients/{id}` банковским
  токеном), и выпускает client JWT:
  - issuer `tit-gateway`, audience `tit-clients`;
  - ключ `ClientAuth:Key` (общий у gateway и agent);
  - claims: `sub` = `client_id` (в демо подписант — сама организация),
    `client_id`, `post_id`, `cert_serial`, `scope=cabinet chat confirm`;
  - TTL 8 часов (демо; refresh не делаем).
- Ответ: `{ accessToken, clientId, expiresAt }`.
- Gateway и agent валидируют client JWT одинаково. Agent больше не валидирует
  банковский issuer.
- `sub = client_id` осознанно: у демо нет отдельной личности пользователя, а банк
  проверяет `signerId == sub`. Появится пользователь — `sub` станет его id, а
  `client_id` останется организацией.

### 5.2. Bank JWT (gateway ↔ bank)

- `BankTokenService` в gateway минтит банковский JWT на `client_id`:
  issuer `tit-bank-mock`, audience `tit`, ключ `Auth:Key`, claims
  `sub`/`client_id`/`post_id`/`cert_serial`.
- Кеш по `client_id`, обновление за 60 секунд до истечения.
- Наружу не отдаётся. `IBankApiClient` получает только этот токен.
- В реальной системе это был бы token exchange/STS; здесь — HMAC и общий ключ,
  осознанно для стенда.

### 5.3. Где какой токен

| Вызов | Токен |
|---|---|
| frontend → gateway `/cabinet/*`, `/confirmations/*` | client JWT |
| frontend → agent `/sessions/*` | client JWT |
| agent → gateway `/mcp` | client JWT пользователя (проброс) |
| gateway → bank `/api/v1/*` | bank JWT из `BankTokenService` |

### 5.4. Переход, а не двойной режим

Gateway и agent переходят на client JWT жёстко: банковский issuer больше не
принимается. `ClientTokenService` выносится в публичный тип, чтобы тесты gateway и
agent минтили токены тем же кодом, что и `dev-login`. Тесты банка продолжают
пользоваться `/_dev/token`. Это механическая миграция тестов, но без «двух правд»
в аутентификации.

`BankTokenService` и `ClientTokenService` — разные типы и разные ключи:
перепутать токен местами нельзя на уровне DI.

## 6. Surface: gateway

### 6.1. Auth

| Метод | Путь | Назначение |
|---|---|---|
| POST | `/api/gateway/v1/auth/dev-login` | dev-выдача client JWT по `clientId` |

### 6.2. Cabinet (client JWT)

| Метод | Путь | Назначение |
|---|---|---|
| GET | `/api/gateway/v1/cabinet/clients` | организации для переключателя (из мока `/_dev/clients`) |
| GET | `/api/gateway/v1/cabinet/dashboard` | профиль, счета с балансами, контрагенты, документы текущего клиента |
| GET | `/api/gateway/v1/cabinet/documents?statusId=&dateFrom=&dateTo=&isFavorite=&search=&limit=&offset=` | список документов |
| GET | `/api/gateway/v1/cabinet/documents/{id}` | карточка документа |
| POST | `/api/gateway/v1/cabinet/documents` | создать черновик из `attributes` |
| PATCH | `/api/gateway/v1/cabinet/documents/{id}` | обновить `attributes` и/или `isFavorite` |
| POST | `/api/gateway/v1/cabinet/documents/{id}/sign` | ручная подпись человека (только `READY`) |
| GET | `/api/gateway/v1/cabinet/accounts/{account}/balance` | баланс одного счёта |

Ручная подпись:

- проверяет ownership по `client_id` из токена и статус `17010`;
- вызывает `POST .../sign` банка с `X-Idempotency-Key`;
- `200` → `DocumentView`; `5xx/таймаут` → `202 { "status": "UNKNOWN" }`;
- в MCP-каталог не попадает.

### 6.3. MCP-инструменты (только agent)

Существующие: `client.get`, `counterparties.find`, `documents.search`,
`documents.get`, `accounts.get_balance`, `finance.calculate`, `reports.forecast`,
`drafts.create`, `drafts.update`, `drafts.cancel`,
`confirmations.request_payment`, `confirmations.get_status`.

Добавляются/меняются:

| Инструмент | Изменение |
|---|---|
| `documents.search` | `docType` становится необязательным; добавляются `statusId`, `isFavorite`, `query`, `limit` до 100; результат — `DocumentView[]` |
| `documents.save` (новый, Proposal) | создать или обновить черновик из полного набора `attributes`; нужен агенту, чтобы готовить платёж «с нуля» |
| `documents.set_favorite` (новый, Proposal) | поставить/снять избранное; используется кабинетом и доступен агенту |

Ограничения: `additionalProperties: false`, активный набор ≤ 10 (как сейчас),
`client_id` не принимается, `sign` нет.

`client.get` убирается из активного core-набора: личность и счета UI получает из
`/cabinet/dashboard`, а модели профиль клиента не нужен. Инструмент остаётся в
реестре и доступен на шаге `PREPARE`, если модель явно попросит профиль.

**Активный набор по шагам** (ровно ≤ 10):

| Шаг | Инструменты |
|---|---|
| `IDLE`, `TOOL_LOOP`, `EXPLAIN` | `documents.search`, `documents.get`, `counterparties.find`, `accounts.get_balance`, `finance.calculate`, `reports.forecast`, `drafts.create`, `documents.save` (8) |
| `PREPARE` | то же + `client.get` (9) |
| `DRAFT` | `documents.search`, `documents.get`, `counterparties.find`, `accounts.get_balance`, `drafts.create`, `drafts.update`, `drafts.cancel`, `documents.save`, `documents.set_favorite`, `confirmations.request_payment` (10) |
| `AWAIT_CONFIRM` | `confirmations.get_status` (1) |
| `AWAIT_RECONCILE` | `confirmations.get_status`, `documents.get` (2) |

`documents.set_favorite` нужен кабинету и доступен агенту только в `DRAFT`; в
остальных шагах он не показывается, чтобы не раздувать набор.

Cabinet- и MCP-пути вызывают **один и тот же** `CabinetService`/`DraftService`,
поэтому данные и правила совпадают.

### 6.5. Шаг агента и сессия в gateway

Сейчас `McpToolClient` берёт `X-Session-Id` и `X-Step` из входящего HTTP-запроса
фронта, а `ToolLoop` меняет только `session.Step` локально. Из-за этого gateway
всегда видит `IDLE`, `confirmations.request_payment` не выдан, а все подтверждения
привязаны к сессии `"default"`.

Исправление:

- `IMcpToolClient.ListToolsAsync`/`CallAsync` получают явные `sessionId` и `step`;
- `McpToolClient` ставит заголовки из аргументов, а не из `HttpContext`;
- `ToolLoop` передаёт `session.Id` и `session.Step`;
- переходы шага в агенте:
  - `IDLE → DRAFT` после успешного `drafts.create`/`documents.save`;
  - `DRAFT → AWAIT_CONFIRM` после `confirmations.request_payment`;
  - `AWAIT_CONFIRM → AWAIT_RECONCILE` при `UNKNOWN`;
  - `AWAIT_CONFIRM/AWAIT_RECONCILE → IDLE` после подтверждённого исхода
    (см. §8.1).
- `DraftStore` в gateway хранит черновики по паре `(client_id, sessionId)`;
  `sessionId` теперь настоящий id сессии агента.

### 6.6. Выход из `AWAIT_CONFIRM` после подтверждения в UI

Фронт после `POST /confirmations/{tokenId}` не вызывает агента, поэтому сессия
осталась бы в `AWAIT_CONFIRM` навсегда. Решение — **сверка в начале следующего
хода**:

1. Если `session.State` — `AWAIT_CONFIRM` или `AWAIT_RECONCILE`, `ToolLoop` до
   вызова модели вызывает `confirmations.get_status` по сохранённому `tokenId`.
2. Gateway расширяет `confirmations.get_status`: возвращает `PENDING`, `SIGNED`,
   `DECLINED`, `EXPIRED` или `UNKNOWN`, читая состояние черновика, а не только
   `Used`.
3. `SIGNED`/`DECLINED` → сессия в `IDLE`, в trace добавляется событие; `PENDING` →
   сессия остаётся в `AWAIT_CONFIRM` и просит человека завершить подтверждение;
   `UNKNOWN` → `AWAIT_RECONCILE`.
4. `session.ActiveTokenId` сохраняется при выдаче подтверждения.

Так «почему так?» и следующий вопрос после оплаты работают без callback из UI в
агент и без того, чтобы агент участвовал в подтверждении.

### 6.4. Конфиг gateway

```json
{
  "Auth": { "Key": "tit-bank-mock-development-key-change-in-production" },
  "ClientAuth": { "Key": "tit-gateway-client-development-key" },
  "Bank": { "BaseUrl": "http://localhost:5080" },
  "Gateway": { "DevAuth": { "Enabled": true } },
  "Cors": { "Origins": ["http://localhost:5173", "http://localhost:4173"] }
}
```

Agent получает тот же `ClientAuth:Key` и `Cors:Origins`, свой `Gateway:BaseUrl`
(`http://localhost:5021`) и больше не содержит банковского `Auth:Key`.

## 7. Единые view-модели

Новый файл `src/Tit.ToolContracts/Views.cs` (используют gateway и agent):

```csharp
public sealed record AttributeView(string EnumName, string? Value);

public sealed record DocumentView(
    long Id,
    string DocType,
    StatusView Status,
    bool IsFavorite,
    string? Number,
    string? Date,          // dd.MM.yyyy
    string? Amount,        // положительная строка для UI
    string? Currency,
    CounterpartyView Counterparty,
    string? DebitAccount,
    string? Purpose,
    AttributeView[] Attributes);

public sealed record StatusView(int Id, string Name, string? IconName, string? StatusColor);
public sealed record CounterpartyView(string? Name, string? Unp, string? Account, string? Bank, string? Bic);
public sealed record AccountView(string Number, string Currency, string Balance, bool IsPrimary);
public sealed record ClientSummaryView(long Id, string Name, string Unp, string Type);
public sealed record DraftView(long DraftId, string State, DocumentView Document);
public sealed record DashboardView(ClientView Client, AccountView[] Accounts,
    CounterpartyView[] Counterparties, DocumentView[] Documents);
public sealed record ClientView(long Id, string Name, string Unp,
    string BranchBic, string BranchName, string Address, string[] Accounts);
```

`Tit.ToolContracts` остаётся независимым от банковских контрактов: view-модели не
ссылаются на `Tit.Bank.Contracts`. Gateway проецирует банковские DTO в эти типы.
Agent не ссылается на банк: он получает `DocumentView` в `ToolResult.Data` и
переизлучает как блок. `ClientView` повторяет нужные кабинету поля профиля без
банковского DTO.

## 8. Agent: контракт ответа

`TurnBlock` получает явные типы вместо «всё в `data`»:

| Блок | Поля |
|---|---|
| `text` | `text` |
| `choices` | `items: [{ id, title, subtitle }]` |
| `draft` | `draft: DraftView` (все реквизиты как в кабинете) |
| `confirm` | `tokenId`, `expiresAt`, `document: DocumentView`, `requiresExplicit: true` |
| `error` | `code`, `message`, `retryable` |
| `data` | запасной вариант для прочих результатов |

Правила формирования:

- `documents.search`, `documents.get`, `documents.save` → `data` с `DocumentView`
  (или массивом), плюс человекочитаемый `text`;
- `confirmations.request_payment` → `draft` + `confirm` с полными реквизитами,
  суммой, получателем, УНП, счётом, банком, назначением и счётом списания
  (уровень данных кабинета, не «просто draftId»);
- `error` — из конверта `ToolResult`, без стектрейса;
- `MessageResponse` = `{ sessionId, blocks, state }`, чтобы фронт мог открыть trace.

`GET /api/agent/v1/sessions/{id}/trace` остаётся; UI показывает цепочку по кнопке
«Почему так?».

## 9. Frontend: что меняется

### 9.1. Новые модули

- `src/api.ts` — базовый fetch: базовые URL из `VITE_GATEWAY_URL` /
  `VITE_AGENT_URL` (по умолчанию `http://localhost:5021` / `http://localhost:5000`),
  `Authorization: Bearer`, разбор конверта ошибки, 401 → повторный dev-login.
- `src/gateway.ts` — `login(clientId)`, `clients()`, `dashboard()`, `documents()`,
  `saveDocument()`, `signDocument()`, `confirm(tokenId, decision)`.
- `src/agent.ts` — `createSession()`, `sendMessage(sessionId, text)`, `trace(sessionId)`.
- `src/format.ts` — `money()` из текущего `mock.ts`.

### 9.2. Удаляется

- `src/fixtures/*.json`, `src/bank.ts` (фикстуры + localStorage), `getAgentReply`
  из `mock.ts`. Данные и состояние теперь только на бэкенде.

### 9.3. Экран

- При старте: `login(2000000020)` → `dashboard()`; состояния загрузки/ошибки.
- Переключатель организаций: `clients()` → `login(id)` → перезагрузка данных.
- Сохранение/редактирование/избранное/подпись: вызовы gateway; после успеха —
  обновление списка с сервера, без оптимистичных локальных подмен.
- «В черновики» и «На подпись» — одна и та же операция сохранения; разница только
  в клиентской валидации. Банк сам ставит `17010`, когда все обязательные
  реквизиты заполнены (`DocumentCompleteness.ApplyStatus`), поэтому отдельного
  флага «ready» нет. «В черновики» разрешает неполные данные, «На подпись»
  требует все поля; если после сохранения статус всё ещё `17000`, UI показывает,
  каких полей не хватает, а не 409 при подписи.
- Чат: `createSession()` при первом сообщении (или при открытии), затем
  `sendMessage`; рендер блоков `text/choices/draft/confirm/error`, кнопки
  approve/decline → `gateway.confirm`; при `SIGNED/UNKNOWN` — перезагрузка
  документов и сообщение результата.
- «Почему так?» — `agent.trace(sessionId)`, вывод цепочки в чате.

### 9.4. CORS

Gateway и agent получают политику `Cors:Origins` (по умолчанию `:5173` и `:4173`).
Vite-прокси не обязателен; CORS работает и для `vite preview`, и для собранного
`dist`.

## 10. BankMock: изменения

- `GET /_dev/clients` (Development, без токена) — массив
  `[{ id, name, unp, typeNameShort }]` для переключателя организаций.
  Это единственный новый маршрут; §7 не расширяется.
- Остальное (фикстуры, статусы, ошибки, fault injection) не меняется.

## 11. Потоки

### 11.1. Вход в кабинет

```
UI → gateway  POST /auth/dev-login {clientId}
gateway → bank GET /api/v1/clients/{id} (bank JWT из BankTokenService)
gateway → UI   {accessToken(client JWT), clientId, expiresAt}
UI → gateway  GET /cabinet/dashboard
gateway → bank GET client, N × balance, counterparties, documents
gateway → UI   DashboardView
```

### 11.2. Ручной платёж

```
UI → gateway POST /cabinet/documents {attributes}
gateway → bank POST /documents, PATCH /documents/{id}
gateway → UI   DocumentView (статус посчитал банк)
UI → gateway POST /cabinet/documents/{id}/sign
gateway → bank POST /documents/{id}/sign (bank JWT)
gateway → UI   DocumentView(17020) | 202 UNKNOWN
```

### 11.3. Чат и подтверждение

```
UI → agent   POST /sessions/{id}/messages
agent → gateway /mcp tools/call (client JWT)
gateway → bank ... (bank JWT)
agent → UI   blocks: text + draft + confirm{tokenId, document}
UI → gateway POST /confirmations/{tokenId} {decision}
gateway → bank POST /documents/{id}/sign (bank JWT)
gateway → UI   {status:SIGNED|DECLINED|UNKNOWN}
UI → gateway GET /cabinet/documents (обновление)
```

## 12. Ошибки

| Где | Поведение |
|---|---|
| Нет/просрочен client JWT | `401`, UI повторяет dev-login (в dev) и показывает сообщение |
| Чужой `client_id` | `403`; сущность другого клиента — `404` |
| Банк 4xx/422 | конверт с `message` из банка, `status` сохраняется |
| Банк 5xx/таймаут на чтении | `502/504` с понятным текстом и `retryable` |
| Банк 5xx/таймаут на подписи | `202 {status:"UNKNOWN"}`, UI не повторяет подпись автоматически |
| MCP-инструмент вне шага/каталога | `TOOL_NOT_ALLOWED`, без падения |
| Подпись не в `READY` | `409` с текущим статусом |

## 13. Тесты и проверка

- Gateway:
  - `POST /auth/dev-login` для существующего/несуществующего клиента;
  - cabinet endpoints без токена → 401; чужой клиент → 403;
  - `sign` только из `READY`, повтор → 409;
  - `sign` отсутствует в MCP `tools/list`;
  - `BankTokenService` не отдаёт bank JWT наружу;
  - `confirmations.get_status` возвращает `SIGNED`/`DECLINED`, а не только `DONE`.
- Agent:
  - client JWT принимается, банковский — нет;
  - `confirm`-блок содержит полный `DocumentView`;
  - `X-Session-Id`/`X-Step` уходят в gateway из `AgentSession`;
  - `AWAIT_CONFIRM` сбрасывается в `IDLE` после `SIGNED` на следующем ходе;
  - неизвестный инструмент → `error`, без падения.
- Тесты gateway/agent минтит `ClientTokenService`; существующие тесты на банковские
  токены переписываются на client JWT, тесты банка остаются на `/_dev/token`.
- BankMock: `/_dev/clients` отдаёт 10 клиентов.
- Frontend: `npm run build` (vue-tsc) без ошибок.
- Ручной E2E: поднять bank → gateway → agent → frontend; вход, дашборд, создание
  черновика, подпись, чат, подтверждение, «почему так?».

## 14. Вне рамок

- Настоящий логин/пароль, роли, MFA, refresh-токены.
- Реальная ЭЦП и production token exchange.
- Изменение качества LLM/промпта: чат по-прежнему требует локальную
  OpenAI-совместимую модель; `RulePlanner` остаётся аварийным режимом.
- Голос, мультибанкинг, Docker/CI.
- Полноценный аудит gateway: в этом изменении достаточно логов запросов и
  событий подписи; расширенный `audit.jsonl` — отдельная задача.

## 15. Решения, оставленные исполнителю

- Точные имена полей view-моделей (зафиксировать один раз в `Views.cs`).
- Формат дат: `dd.MM.yyyy` для UI, `yyyy-MM-dd` для фильтров банка.
- Порядок документов в выдаче: как отдаёт банк (по id) или новые сверху; UI
  сортирует сам.
- Лимит дашборда: 100 документов на клиента (у мока максимум 30).
- Где хранить client JWT: `sessionStorage` (не `localStorage`).
- Удалять ли `src/fixtures/*.json` из репозитория или оставить как справочный
  материал без импорта.

## 16. Решено по итогам builder check

- Сессия и шаг агента передаются в gateway явно (§6.5), а не заголовками фронта.
- Выход из `AWAIT_CONFIRM` — сверка `confirmations.get_status` в начале
  следующего хода (§6.6).
- «Черновик» vs «На подпись»: полнота реквизитов решает статус, отдельного флага
  нет (§9.3).
- Активный набор по шагам зафиксирован таблицей (§6.3), `client.get` убран из
  core.
- Переход на client JWT — жёсткий, без двойного приёма токенов (§5.4).
- `post_id`/`cert_serial` — опциональные поля `dev-login` с дефолтами мока;
  `sub = client_id` (§5.1).
