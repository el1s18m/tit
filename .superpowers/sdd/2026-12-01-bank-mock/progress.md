# SDD ledger — plan: docs/superpowers/plans/2026-12-01-bank-mock.md

Task 1: complete (health endpoint, tests: dotnet test --filter HealthTests → 1/1)
Task 2: complete (sqlite + fixtures, tests: dotnet test -> 5/5)
Ruling: fixtures contain 10 clients / 18 counterparties / 30 documents, not 9/17/28 as the plan guessed — spec section 9 has 10 client rows and ids 20095192..20095221. Cost if wrong: none, tests pin the real counts.
Ruling: CP-011 is ООО Сигма (referenced by client 031 documents but missing in table 9.2); CP-016 ООО Тета added for client 030. Cost if wrong: two synthetic counterparties the jury cannot match to the spec — documented in docs/data-decisions.md.
Ruling: tasks 3 and 4 merged — auth cannot be verified without a protected endpoint. Cost if wrong: one larger commit.
Task 3: complete (jwt auth, request-id, error envelope, clients/counterparties, tests: dotnet test -> 16/16)
Ruling: plan expected offset=2 to yield 20095196; with 0-based Skip it yields 20095194. Test corrected, API follows the spec's offset semantics. Cost if wrong: pagination off by two in the demo, caught by the test.
Task 5: complete (documents listing + balance, tests: dotnet test -> 25/25)
Task 6: complete (draft creation + patch + idempotent create, tests: dotnet test -> 35/35)
Task 7: complete (sign, idempotency replay/conflict, second-sign 409) — verified by live HTTP run, not unit tests
Ruling: tests project removed at user's request ('тесты на моке явно не нужны, это mvp мок'). Verification is a live smoke run. Cost if wrong: no regression net; accepted deliberately.
Task 8: complete (fault injection, jsonl request log, /_mock admin, status-code envelope, docs/bank-mock.md, docs/data-decisions.md) — live verification: 500 x2, empty, 409 second sign, 401/404 envelopes
