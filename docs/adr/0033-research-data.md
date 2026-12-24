---
status: accepted
date: 2026-12-24
---

# 0033 Research data: a de-identified copy, checks, data queries and freezes that never change

Builds screens S14 and S15 and pipelines 2 to 5 of `docs/users-and-screens.md` §4. Keeps ADR 0006 (site isolation), ADR 0011 (audit), ADR 0032 (schema `analytics`, role `triagehub_analyst`) and `docs/data-protection.md` §5.

## Context
The trial's data analyst receives data from seven sites, checks it, asks the sites about doubtful values, and hands a fixed dataset to the biostatistician. Three things must hold: the analyst never sees who the patient is; a site's clinical record is never rewritten for research; and a result can be traced to the exact files it came from, months later.

## Decision
1. **One module, `Research`** (schema `research`). It owns the refresh, the checks, the data queries and the freezes. No other module depends on it.
2. **The reporting copy is a table, `analytics.research_visit`**, one row per arrival at all seven sites, and since ADR 0045 one per keyed-in paper form (`source` = `paper`). It is rebuilt in one transaction, every night at 02:00 IST and on demand; readers see the old copy until the new one commits. It sits in the schema of ADR 0032 and is read through the same role, `triagehub_analyst`, which may read this table for all sites. The live `analytics.visit` view stays as it is: one site, for the data assistant.
3. **Pseudonyms are random**, kept in `research.pseudonym`, readable by the system role only. They stay the same across refreshes, so a query and a freeze can name a record. The copy has no name, phone, address, UHID, birth date, staff id, token or free text. Age is in 5-year bands.
4. **Exact times stay in the copy.** Moving dates could put a record in the wrong stepped-wedge period (data-protection §5). So the copy is still personal data: it is for signed-in central roles, and each read of records and each download is audited.
5. **Checks read values, not flags.** The catalogue is fixed in code: missing, impossible, late and duplicate. The generator's planted errors also set flags; a check that read those flags would prove nothing. A test compares findings with the generator's manifest: found, planted, false alarms.
6. **A correction is a research record, not an edit of the clinical record.** Triage rows are append-only and medico-legal. Site staff answer a query with a code (`corrected`, `confirmed`, `not_available`, `duplicate`) and, for `corrected`, a value. The correction is applied to the copy at each refresh. The audit log keeps the old and the new value.
7. **Site answers are codes and values, with no free text**, so a name cannot reach the analyst through a note. The analyst's question may be free text, because the analyst has no names to leak.
8. **Query life:** `open` → `answered` → `closed`. The analyst may send an answer back (`answered` → `open`). Only site staff at that site answer; only the analyst or biostatistician closes.
9. **A freeze stores its files**, compressed, with row counts, criteria, open queries and one SHA-256 per file. Rows are insert-only for the runtime roles, and a trigger refuses an update or delete by anyone. A download returns the stored bytes. A mistake is fixed by a new freeze that names the old one. A label is used once, so a slow request that seems to fail cannot make a second, permanent copy.
10. **Central roles write through a system-role transaction.** The all-sites scope is read-only (ADR 0006) and stays so. The endpoint checks the role first, then does the one named write as the system role, with the person as the audit actor.

## Small groups
Tables of patient characteristics hide counts of 1 to 4, as ADR 0032 does. Error counts are shown exactly: they count data faults, and the same reader may open the records behind them. Before a freeze, a combination of sex and age band with fewer than 5 people loses its age band, on every visit of those people (a birthday puts one person in two groups), and so on until no small group is left; the README says how many rows this touched.

## Considered options
| Option | Why not |
|---|---|
| A live view for all sites | Every check would scan the clinical tables, and a number could change while the analyst reads it. |
| Materialised view | A refresh cannot apply row-level security, corrections and pseudonyms as clearly; the owner role would run it. |
| Change the triage row when a site corrects it | Rewrites a medico-legal record for research. |
| Store only the query and rebuild a freeze on demand | Any later correction would change an old freeze. |
| Pseudonym = hash of the UHID | Can be reversed by hashing every possible UHID. |
| REDCap or OpenClinica | Good tools for keyed-in forms. Here the data already exists in the application, so they would add a second system and a transfer. |

## Consequences
- The copy can be up to one day old. The screen shows its time and offers a refresh.
- The full rebuild is simple and safe for this volume. At several million rows it would become incremental.
- Freezes take database space. They are compressed, and the screen shows their size.
- An application role with `triagehub_system` access could re-identify a record. The pseudonym table is the key to protect.

## Defending it (likely drill-downs)
- *Is it anonymous?* No. It is pseudonymised, and still personal data while the key table exists.
- *How do you know the checks work?* The generator lists every planted error; the test counts found, missed and false alarms.
- *Can someone change a frozen file?* Not through the application, and a trigger blocks direct SQL. A changed file would no longer match its SHA-256.
