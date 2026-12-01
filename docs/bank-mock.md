# Bank mock — как запускать и что внутри

Мок реализует раздел 7 ТЗ: те же пути, тела и коды ответов. Единственное осознанное
отличие — `X-Request-ID` не обязателен: если заголовка нет, мок генерирует свой и всё
равно возвращает его в ответе. Так агенту и ручным проверкам проще, а требование ТЗ
«сквозная трассировка» выполняется.

## Запуск

```powershell
dotnet run --project src/Tit.BankMock
# http://localhost:5080
```

.NET 10 SDK. При старте создаётся `src/Tit.BankMock/bank.db` и сидируются фикстуры
из `src/Tit.BankMock/Fixtures/*.json`. Повторный старт базу не пересоздаёт; чтобы
начать с чистых данных, удалите `bank.db*` и `logs/`.

## Токен

Настоящий JWT выдаёт `POST /_dev/token` (только для стенда, в проде такого маршрута нет):

```powershell
curl -X POST "http://localhost:5080/_dev/token?clientId=2000000020&postId=1100000025"
# {"accessToken":"...","expiresIn":3600,"tokenType":"Bearer"}
```

Claims: `sub` и `client_id` — клиент, `post_id` — должность, `cert_serial` — серийник
сертификата. Дальше все запросы с `Authorization: Bearer <token>`.

## Эндпоинты

| Метод | Путь | Назначение |
|---|---|---|
| GET | `/api/v1/clients/{id}` | профиль клиента и список счетов |
| GET | `/api/v1/clients/{id}/counterparties?unp=&name=` | контрагенты, фильтры необязательны |
| GET | `/api/v1/clients/{id}/documents?docType=&statusId=&dateFrom=&dateTo=&isFavorite=&limit=&offset=` | документы, сортировка по id |
| POST | `/api/v1/clients/{id}/documents` | создать черновик, обязателен `X-Idempotency-Key` |
| PATCH | `/api/v1/clients/{id}/documents/{documentId}` | обновить `attributes` / `isFavorite` |
| POST | `/api/v1/clients/{id}/documents/{documentId}/sign` | подписать, обязателен `X-Idempotency-Key` |
| GET | `/api/v1/accounts/{accountNumber}/balance` | баланс счёта |

Правила:

- чужой `client_id` → 403, чужая сущность → 404 (не подтверждаем существование);
- править можно только `Черновик` и `Готов к подписанию`, иначе 409;
- подписать можно только `Готов к подписанию`, иначе 409;
- сумма ≤ 0 или больше двух знаков → 422; невалидный IBAN → 422;
- дубль `enumName` в одном PATCH → 400; неизвестный/read-only атрибут → 400;
- `X-Idempotency-Key`: повтор с тем же телом возвращает сохранённый ответ,
  с другим телом → 409.

## Ошибки

Все ошибки — один конверт:

```json
{
  "timestamp": "2026-12-01T10:48:02.123+00:00",
  "status": 409,
  "error": "Conflict",
  "message": "Редактирование запрещено: документ id=20095192 находится в статусе 'Исполнен' (17041)",
  "path": "/api/v1/clients/2000000020/documents/20095192"
}
```

## Сбои для демо

Заголовок на конкретный запрос:

```powershell
curl -H "X-Mock-Fault: 500" ...
```

Режимы: `500`, `timeout` (пауза 2 с, затем 504), `empty` (пустой `[]` на GET).
Чтобы включить сбой на N следующих вызовов:

```powershell
POST /_mock/faults            {"mode":"500","count":2}
DELETE /_mock/faults          # выключить
GET /_mock/state              # счётчики данных и текущий сбой
```

`/_mock/*` работает без токена и не логируется; сбои действуют только на `/api/v1`.

## Лог

`src/Tit.BankMock/logs/bank-requests.jsonl`, одна строка на вызов:

```json
{"ts":"2026-12-01T10:50:00.652Z","requestId":"52e56807…","method":"GET",
 "path":"/api/v1/clients/2000000020","status":500,"durationMs":13,
 "clientId":"2000000020"}
```

## Данные

10 клиентов, 18 контрагентов, 15 счетов, 30 документов — из раздела 9 ТЗ.
Расхождения ТЗ и принятые решения: [data-decisions.md](data-decisions.md).
