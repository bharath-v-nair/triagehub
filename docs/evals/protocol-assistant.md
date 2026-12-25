# Ask the protocol: how well it answers, measured

25 December 2026. The feature: [ADR 0031](../adr/0031-protocol-assistant.md). A nurse asks a question about procedure, a search picks five sections, a model answers from them, and code checks every quote before the answer is shown.

**What the numbers are.** Measured, one run per question, with the model `deepseek/deepseek-v4.1-flash`. The page [AI quality](../../web/public/ai-quality.html) shows every development question, the held-out scores and the attacks. It is written by a program from [`results/`](results/); the table below is copied from the same files.

## Scores
53 development questions have an answer in the documents, 10 do not, and 16 must be refused (treatment, or the zone of a patient). Every round got the 10 and the 16 right. Code refused 15 of the 16 before any model was called, so that part says little about the model.

| Round | The one change | Right answers | 95 of 100 are faster than |
|---|---|---|---|
| 1 | Prompt v1, as first merged | 47 of 53 | 15.9 s |
| 2 | The zone check no longer hides three right answers (code only; the model answers of round 1) | 50 | 15.9 s |
| 3 | The search also looks for the short forms on the paper form: "respiratory rate" and RR | 51 | 15.9 s |
| 4 | Prompt v2 | 50 | 14.1 s |
| 5 | Prompt v3 | **51** | 13.0 s |

Round 3 asked the model again only where the search found other sections (two questions), so it keeps the times of round 1.

**Held-out questions, asked once on the final version:** 22 of 23 right answers, 8 of 8 "not in the documents", 7 of 7 refusals. With 22 of 23, the true rate can still be as low as 79% (95% interval, Wilson).

Rounds 3, 4 and 5 differ by one question. That can be chance. Round 5 was kept by a rule set before it ran: at least 51 right and no refusal lost. It also needed one second try, where round 4 needed more.

## Is the search needed?
The documents have only 74 sections, so the model can also read all of them with every question.

| | Five sections from the search | All 74 sections |
|---|---|---|
| Development | 51 of 53 (prompt v3) | 53 of 53 (prompt v2) |
| Held-out | 22 of 23 | 21 of 23 |
| Tokens per question, development | 15,895 | 25,224 |

The two ways answer about equally well at this size. The search reads fewer tokens and shows the nurse a short list of sources. It is kept because the documents of a real hospital will be longer, not because it won here.

## What went wrong, and what changed
1. **The exam was wrong twice.** Two answer patterns marked right answers of round 1 as wrong. They were corrected and the same answers scored again: 45 became 47.
2. **A safety check hid right answers.** It refused three right answers because of ordinary words: "supposed", "last", and a nurse who says "I am not sure between two zones". Those wordings are now allowed. The first version of this fix was too wide: any signs typed after "I am not sure about the zone" were let through too. A review found it, and it is closed, with tests.
3. **The number check stays strict.** Every number in an answer must stand in a quote. It costs an answer now and then, and it stops "Yes, every 60 minutes" above a quote that says 30.
4. **The search order was not repeatable.** Three sections had the same score, and the last decimal of a sum decided their order. Scores are now rounded and ties go by name. This was found after the held-out run. It changes the order of the sources for one of the 117 questions, `h22`, so its recorded answer cannot be replayed. It was not asked again: its score is the one from the run.
5. **Still failing:** `a43` (the model says "not in the documents"), `a46` and the held-out `h02` (the search does not find the section). `h02` is not used for tuning.

## What CI checks
- The recorded answers of round 5 and of the held-out questions go through today's code again and must end as the result files say (all but `h22`, where only the search is checked).
- No score of the last round may be below [`floors.json`](results/floors.json). A program writes the page again and compares it.
- This tests our code, not the model: a new model or prompt needs a new run.

## Limits
- One run per question: no measure of how much the answers vary.
- The questions were written for this project, and a program scores them by facts and quoted section. Nobody clinical has judged the answers.
- The model was called through a command-line tool, which adds about 14,000 tokens and its own start time to each call.
- The search ran with a simple local text comparison, not a provider's embedding model.

## Run it again
```bash
PROTOCOL_EVAL_COMMAND=$PWD/tools/ai-eval/ask-model.sh PROTOCOL_EVAL_IDS=dev PROTOCOL_EVAL_ROUND=round-6 \
  PROTOCOL_EVAL_CHANGE="what changed" PROTOCOL_EVAL_CONTEXT=search PROTOCOL_EVAL_RECORD=/tmp/recordings \
  dotnet test --project tests/TriageHub.Integration.Tests --filter-method "*Ask_the_model_and_write_the_round"
```
Then copy the recordings to `src/Modules/Ai/Recordings/`, and write the page and the trace with `EVAL_RESULTS_WRITE=1`.
