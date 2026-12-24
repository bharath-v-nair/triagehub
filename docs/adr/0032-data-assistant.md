---
status: accepted
date: 2026-12-15
---

# 0032 Data assistant ("Ask the pilot data"): the model writes SQL, a person approves it, a guard and a read-only role run it

Builds AI4 on the AI0 gateway (ADR 0029) and the eval pattern of ADR 0031. Re-decides nothing: ADR 0013's boundaries stand (no AI suggests, changes or ranks a zone; no identifiable data leaves the server), and so do ADR 0029's gateway, masking, switch, budget, ledger and record/replay, and ADR 0030's measures. Used by the engineer in the **simulated pilot** (ADR 0030) for the weekly report and ad-hoc questions.

## Context
In the trial run, the HOD asks every Monday "how did last week go?" and, in between, questions nobody built a screen for ("how many Red patients came by ambulance at night in week 12?"). Writing SQL by hand for each is slow, and giving a model the database is unsafe: a model can be talked into `drop table`, into reading names, or into a query that runs for an hour. The data is health data under the DPDP Act 2023, even when synthetic, so the design must hold for real rows.

## Decision
- **Flow: question → SQL shown → a person approves → it runs.** The model only drafts. The screen shows the SQL and the model's one-line explanation; nothing runs until the person who asked presses "Run this query". The server stores the draft and runs **exactly the stored SQL**, never SQL sent back by the browser.
- **Five layers, each enough on its own for the worst cases:**
  1. **De-identified views** in schema `analytics` (`visit`, `incident`, `protocol_question`): no name, phone, address, UHID, patient or staff id; age in 10-year bands; times to the minute only where a measure needs them. These are the only relations a query may name.
  2. **SQL guard** (`src/Modules/Ai/Data/SqlGuard.cs`), deterministic, fails closed: one `SELECT` or `WITH … SELECT`; no comments, second statements, quoted identifiers, dollar or escape strings, `||`; no catalog names (`pg_*`, `information_schema`, `reg*` types); no write, lock, session or utility keyword anywhere (`into`, `for`, `set`, `recursive`, `lateral`…); only listed functions (aggregates, `round`, `date_trunc`, `extract`, `coalesce`…) and casts, typed literals included (`numeric`, `date`, `interval`, timestamps); FROM and JOIN name only the views or a CTE (named right after `with`), never a function; a query over `visit` must output `count(*) as patients`, has no `union`/`intersect`/`except`, and has one FROM item per level (no join, no comma), so one patient's row cannot be multiplied into five. It is a lexer and a small FROM walker, not a full parser: anything it cannot place is blocked.
  3. **Read-only database role `triagehub_analyst`** (login, `noinherit`, no `bypassrls`): `select` on the `analytics` views only, and on the base tables only the non-identifying columns the views read (column grants). Even a query that slipped past the guard cannot read a name, phone, address or UHID.
  4. **Read-only transaction with limits:** `set transaction read only`, `statement_timeout` 5 s, `idle_in_transaction_session_timeout`, the site scope set per transaction like the API's (row-level security), and the query wrapped as `select * from (<query>) as q limit 201`; the screen shows at most 200 rows and says when there were more.
  5. **Small-number suppression** (`SmallCells`) on every result over `visit`: a row whose `patients` is under 5 is left out whole (a label can single a person out), and the screen says how many groups were left out; in the rows shown, any other count of 1–4 is "<5".
- **Prompt injection** in the question can only change the SQL the model drafts, and that SQL still meets the guard, the role, the transaction and a person's approval. The question is masked (ADR 0029) before it leaves the server; the model sees the view definitions (names, columns, meanings), never rows.
- **Fixed-shape output** (`Prompts/data-assistant/v1`): `kind` (`sql` or `cannot_answer`), `sql` (≤ 2,000 characters), `explanation` (≤ 300 characters). The guard is the feature's own check (ADR 0029 `Check`): a blocked draft gets the one repair turn, told only the guard's code; then "No safe query for this question".
- **Weekly pilot report** is fixed SQL in the code, not a model's: the ADR 0030 measures for any week 1–13, run through the same guard, role and transaction. It needs no model, so it works with AI off or over budget, and it is the check that the views are right: a test loads pilot B and compares every week with ADR 0030's generator.
- **Who:** site staff with the admin or doctor role at their own site (the pilot's engineer is an admin). Per-site switch and budget as ADR 0029.
- **Query log** (`ai.data_query`, append-only, site-scoped): who, when, the guard's code, the views read, the SQL's SHA-256, row and hidden-cell counts, the call id; the SQL text itself is kept (it holds no patient data, and an auditor must see what ran), the question text is not.
- **Evaluation** on Replay in CI, as ADR 0031: known questions with the expected answer (execution accuracy against pilot B), and the forbidden set (DDL/DML, other schemas, `pg_sleep`, `pg_read_file`, several statements, comments that hide a statement, injection in the question) that must be blocked 100%. Recordings for it are hand-written (no key); the file says so.

## Considered options
| Option | Why not |
|---|---|
| Let the model run SQL as a tool, no approval | One bad draft runs before anyone sees it; approval makes the person accountable and teaches them the query. |
| A full SQL parser (libpg_query bindings) | A native dependency for a small allow-list; the lexer blocks whatever it cannot place, and the role and grants stand behind it. Swap in a parser if the allowed SQL grows. |
| `EXPLAIN` first to check the relations | The plan names base tables under the views, so it checks the wrong thing; the role's grants are the real database-side check. |
| A materialised de-identified copy | A refresh job and stale numbers for one site's ~37,000 visits; views over the live tables with column grants give the same protection. |
| Suppress by rewriting the SQL (`having count(*) >= 5`) | Rewriting SQL is a second parser; suppressing the result is simple and also covers measures. |
| Let the browser send the SQL to run | The approved SQL could be swapped after approval; the server runs only the draft it stored. |

## Consequences
- Suppression covers counts and measures of small groups, not every inference: two approved queries can still be differenced, and a text label chosen by a `case` on a count can say "few". The approval, the admin-only role and the query log are the controls for that; a real study would add a disclosure review before any export.
- The site scope is a session setting, and the guard is what stops a query from changing it (`set_config` is not a listed function); the role cannot see other schemas' identifying columns either way.
- The guard blocks valid SQL it does not need (quoted identifiers, `values`, recursive CTEs, named windows, joins over `visit`); the prompt tells the model the allowed shape, and the eval set shows how often a useful question is blocked.
- A new view or column is a migration plus a line in the guard's allow-list and the prompt's view list; the eval set is re-run.
- **As built:** the log is one append-only table. An `ask` row is the stored draft and a `run` row is its approval, so approving twice is two rows. A result is returned only after its row is written. The kill switch also stops a stored draft; the weekly report still works.
- The gateway check adds two rules to the guard: no masked placeholder in the SQL (it would be unmasked into the log), and no value, label or long number that copies a word of the question neither the prompt nor SQL knows (a name typed without a title is not masked). So a new label word in a question can cost an answer; the repair turn or other words get it back.
- A column the model invents passes the guard and fails at the database ("could not run this query"); checking columns before approval would need a prepare round trip and is not built.
- **Guard rules added in review (24 Dec 2026):** a reserved word is never a label (`1 as distinct from registration.patient` selected from the table), a query must read a view, a subquery over `visit` is never a value, and two columns named `patients` hide every row.
- **Known limit:** an aggregate narrowed by `filter`, `case` or `in (select …)` to one patient (`min(disposition) filter (where …)`) still passes beside a large count. No name can come out, but a person who already knows the patient's day and age band could learn an outcome. The controls are the approval, the admin-or-doctor role, one site, and the log that keeps the SQL. A real study would allow only fixed measures or add noise.
- **No analyst connection (24 Dec 2026):** the setting is optional. Without it the API starts and logs `Feature off`; `GET /ai/data/status` answers `available: false`, the screen shows one sentence in place of the forms, and no model is called. On the hosted demo the database role then has no password, so nobody can sign in as it.
