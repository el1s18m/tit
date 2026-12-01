# План реализации: связка frontend ↔ gateway ↔ agent ↔ bank

> Спека: `docs/superpowers/specs/2026-12-01-frontend-gateway-integration-design.md`
> Режим: inline execution (executing-plans), TDD по каждой задаче.

## Global constraints

- `client_id`/`sub` только из проверенного client JWT.
- `sign`/`transfer`/`approve` отсутствуют в MCP-каталоге (`Registry_has_no_irreversible_tool` зелёный).
- Кабинет не ходит в банк напрямую и не импортирует `Tit.Bank.*`.
- Cabinet и MCP используют одни view-модели (`Views.cs`).
- Ошибки банка → понятный конверт, не стектрейс.
- Все ручные действия меняющие данные идут через gateway.

## Tasks

### Task 1 — Общие view-модели
- Создать `src/Tit.ToolContracts/Views.cs` с `AttributeView`, `DocumentView`,
  `StatusView`, `CounterpartyView`, `AccountView`, `ClientSummaryView`,
  `DraftView`, `DashboardView`, `ClientView`.
- Тест: сериализация/десериализация round-trip, отсутствие ссылок на `Tit.Bank.*`.
- Acceptance: `dotnet build` зелёный.

### Task 2 — Gateway auth: client JWT + bank JWT
- `Tit.ToolGateway/Auth/ClientTokenService.cs` (issuer `tit-gateway`, audience
  `tit-clients`, key `ClientAuth:Key`, claims sub/client_id/post_id/cert_serial,
  scope; TTL 8h).
- `Tit.ToolGateway/Auth/BankTokenService.cs` (issuer `tit-bank-mock`, audience
  `tit`, key `Auth:Key`, cache by client_id, refresh 60s before expiry).
- Gateway JWT bearer: validate client token (issuer/audience/ClientAuth:Key).
- `ToolContext` получает `BankToken`; `InvokeAsync` минтит bank token из
  `BankTokenService` по client_id.
- `POST /api/gateway/v1/auth/dev-login` (Development + `Gateway:DevAuth:Enabled`)
  body `{clientId, postId?, certSerial?}`; проверяет клиента банком; возвращает
  `{accessToken, clientId, expiresAt}`.
- Обновить тесты gateway, чтобы минтили client JWT через `ClientTokenService`.
- Acceptance: gateway тесты зелёные; bank token не отдаётся наружу.

### Task 3 — BankMock `/_dev/clients`
- `GET /_dev/clients` (Development, без токена) → `[{id,name,unp,typeNameShort}]`.
- Тест: 10 клиентов.
- Acceptance: bank тест зелёный.

### Task 4 — Gateway Cabinet API
- `CabinetService`: проекции `DocumentDto → DocumentView`, `ClientDto → ClientView`,
  `BalanceDto → AccountView`; dashboard собирает клиента, счета, контрагентов,
  документы; список с фильтрами (statusId/dateFrom/dateTo/isFavorite/search).
- `CabinetEndpoints`: `GET clients`, `GET dashboard`, `GET documents`,
  `GET documents/{id}`, `POST documents`, `PATCH documents/{id}`,
  `POST documents/{id}/sign`, `GET accounts/{account}/balance`.
- Sign: ownership + статус 17010, `X-Idempotency-Key`; 5xx/таймаут → `202 UNKNOWN`.
- `IBankApiClient` расширить `CreateDocumentAsync` (attributes в одном вызове)
  или создать+patch; и `PatchDocumentAsync` c `isFavorite`.
- Тесты: dev-login, cabinet без токена 401, чужой клиент 403, sign только READY,
  повтор 409, sign отсутствует в MCP list.
- Acceptance: gateway тесты зелёные.

### Task 5 — MCP tools
- `documents.search`: `docType` опционален; `statusId`, `isFavorite`, `query`,
  `limit` до 100; результат `DocumentView[]`.
- `documents.save` (Proposal): create/update черновик из полного `attributes`.
- `documents.set_favorite` (Proposal).
- Exposure: core без `client.get`; `PREPARE` + `client.get`; `DRAFT` набор из
  спеки; `AWAIT_CONFIRM`/`AWAIT_RECONCILE`.
- `confirmations.get_status`: `PENDING|SIGNED|DECLINED|EXPIRED|UNKNOWN` из
  состояния черновика.
- Тесты: набор ≤10, sign нет, `documents.save`/`set_favorite` в DRAFT,
  `client.get` в PREPARE.
- Acceptance: gateway тесты зелёные.

### Task 6 — Agent
- Валидация client JWT (issuer `tit-gateway`, audience `tit-clients`,
  `ClientAuth:Key`); банковский токен больше не принимается.
- `IMcpToolClient.ListToolsAsync/CallAsync(token, sessionId, step, ct)`; заголовки
  из аргументов; `ToolLoop` передаёт `session.Id`/`session.Step`.
- Переходы шага: IDLE→DRAFT после `drafts.create`/`documents.save`;
  DRAFT→AWAIT_CONFIRM после `confirmations.request_payment`;
  AWAIT_CONFIRM→AWAIT_RECONCILE при UNKNOWN.
- Сверка в начале хода при AWAIT_CONFIRM/AWAIT_RECONCILE через
  `confirmations.get_status`; сохранить `session.ActiveTokenId`.
- `TurnBlock` явные типы: text/choices/draft/confirm/error/data.
- `MessageResponse = { sessionId, blocks, state }`.
- Тесты: client JWT проходит, bank JWT нет; confirm содержит DocumentView;
  X-Session-Id/X-Step из сессии; AWAIT_CONFIRM→IDLE после SIGNED.
- Acceptance: agent тесты зелёные.

### Task 7 — Frontend
- `src/api.ts` (base fetch, bearer, error envelope, 401 → dev-login retry).
- `src/gateway.ts` (login, clients, dashboard, documents, saveDocument,
  signDocument, confirm, setFavorite).
- `src/agent.ts` (createSession, sendMessage, trace).
- `src/format.ts` (money).
- Переписать `App.vue` на gateway/agent; состояния загрузки/ошибки;
  переключатель организаций; сохранение/подпись/избранное через gateway;
  чат с блоками text/choices/draft/confirm/error; «Почему так?».
- Удалить `fixtures/*`, `bank.ts`, `getAgentReply` из `mock.ts`.
- Vite `VITE_GATEWAY_URL`/`VITE_AGENT_URL`.
- Acceptance: `npm run build` без ошибок.

### Task 8 — Конфиг, CORS, E2E
- Gateway appsettings: Auth:Key, ClientAuth:Key, Bank:BaseUrl, Gateway:DevAuth,
  Cors:Origins.
- Agent appsettings: ClientAuth:Key, Cors:Origins; убрать банковский Auth:Key.
- `UseCors` в gateway/agent.
- Собрать solution, прогнать все тесты, ручной smoke: bank → gateway → agent.

## Review Focus
- Инварианты §3 (identity из токена, отсутствие sign в MCP, границы банка).
- Один `DocumentView` в cabinet и MCP.
- 202 UNKNOWN на подписи и отсутствие авто-повтора.
- CORS для 5173/4173.
