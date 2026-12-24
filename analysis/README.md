# Study analysis

Turns a data freeze into the study results, by the [analysis plan](../docs/research/analysis-plan.md).

> **Demonstration on demo data.** Every visit is generated and the effect is invented. No hospital or funder ran this study or found these results.

```bash
cd analysis
python3.13 -m venv .venv
.venv/bin/pip install --require-hashes -r requirements.txt
.venv/bin/python -m study freeze results
.venv/bin/python -m pytest
```

| Path | What |
|---|---|
| `freeze/` | The data freeze of the final analysis, as the application gave it out: all 8 periods of the planned study, 1 in 20 visits. `visits.csv` is stored compressed; its SHA-256 is of the plain file |
| `study/` | `freeze` checks the hashes, `clean` applies the counting rules, `model` holds the statistics, `results` collects every number |
| `results/results.json` | The output. A test builds it again from the freeze and compares |

The demo data covers the whole planned study, so its days run to 25 February 2027. To make a new freeze (Docker needed), run the application with its clock set after the last day, then the analysis:

```bash
WRITE_STUDY_FREEZE=1 dotnet test --project tests/TriageHub.Integration.Tests --filter-class '*StudyFreezeTests'
```

A changed package version goes in `requirements.in`, then:

```bash
uv pip compile --universal --python-version 3.13 --generate-hashes --no-header requirements.in -o requirements.txt
```
