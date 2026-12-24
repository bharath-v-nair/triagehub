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
| `study/` | `freeze` checks the hashes, `clean` applies the counting rules, `model` holds the statistics, `results` collects every number, `report` writes the report |
| `results/results.json` | The output. A test builds it again from the freeze and compares |
| `results/report.html` | The study report, made from the two result files. Open it in a browser; print it for A4 pages |
| `results/method.json` | The score of the method on generated trials with a known answer ([what it shows](../docs/research/method-check.md)) |

The demo data covers the whole planned study, so its days run to 25 February 2027. To make a new freeze (Docker needed), run the application with its clock set after the last day, then the analysis:

```bash
WRITE_STUDY_FREEZE=1 dotnet test --project tests/TriageHub.Integration.Tests --filter-class '*StudyFreezeTests'
```

## Check of the method

Makes 800 whole trials (about 700 MB of files, which git ignores), then analyses them. On a laptop with nothing else running it takes about 10 minutes.

```bash
dotnet run -c Release --project ../tools/Synthetic -- trials --count 200 --seed 1 --out ../tools/Synthetic/out/trials/effect
dotnet run -c Release --project ../tools/Synthetic -- trials --count 200 --seed 1 --app-minutes 24 --out ../tools/Synthetic/out/trials/none
dotnet run -c Release --project ../tools/Synthetic -- trials --count 400 --seed 1001 --out ../tools/Synthetic/out/trials/fresh
.venv/bin/python -m study.method ../tools/Synthetic/out/trials/effect ../tools/Synthetic/out/trials/none ../tools/Synthetic/out/trials/fresh results
```

## Packages

A changed package version goes in `requirements.in`, then:

```bash
uv pip compile --universal --python-version 3.13 --generate-hashes --no-header requirements.in -o requirements.txt
```
