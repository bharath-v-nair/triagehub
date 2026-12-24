"""§10 and §11: scores the method on many generated trials with a known answer, and gives the power of the design.

python -m study.method <folder with an effect> <folder with no effect> <folder with an effect, fresh seeds> <output folder>
The folders come from: dotnet run -c Release --project tools/Synthetic -- trials (see README.md)
"""

import argparse
import json
import math
import os
from concurrent.futures import ProcessPoolExecutor
from pathlib import Path

import numpy as np
import pandas as pd
from scipy import stats

from study import LABEL, PLAN_VERSION
from study.model import mixed, summaries
from study.results import number

PLANTED = 11 / 24
SITES, PERIODS, DF = 7, 8, 41

# The shape of the demo data, for the simulations: spread of the log minutes in a hospital-period, and between hospital-periods.
VISIT_SD, CELL_SD = 0.55, 0.07
VISITS_PER_DAY = (260, 180, 150, 130, 120, 110, 107)
SIMULATIONS = 4000
SHARES = {"1 in 20 visits": 1 / 20, "1 in 5 visits": 1 / 5, "Every visit": 1.0}
RATIOS = (0.98, 0.95, 0.92, 0.90, 0.85, 0.80)


def fit_trial(path: Path) -> tuple[float, float, float, float]:
    """The estimate and its error by the main model, then the same two by check S1."""
    data = pd.read_csv(path)
    minutes = (pd.to_datetime(data["triaged_at"]) - pd.to_datetime(data["arrived_at"])).dt.total_seconds() / 60
    data = data.assign(period=data["period_index"], app=(data["site_mode"] == "triagehub").astype(int), log_minutes=np.log(minutes.clip(lower=0.5)))
    main, s1 = mixed(data).effect, summaries(data, "log_minutes", weighted=False)
    return main.estimate, main.error, s1.estimate, s1.error


def score(folder: Path, truth: float) -> dict:
    """How well the main model does over the trials of a folder, and check S1 on the same trials."""
    paths = sorted(folder.glob("trial-*.csv"))
    # Half of the processors: the fits are independent, and the machine stays usable.
    with ProcessPoolExecutor(max_workers=max(1, min(4, (os.cpu_count() or 2) // 2))) as pool:
        estimate, error, s1_estimate, s1_error = np.array(list(pool.map(fit_trial, paths, chunksize=5))).T
    estimates = [number(math.exp(e), 3) for e in np.sort(estimate)]
    return summarise(estimate, error, truth) | {"s1": summarise(s1_estimate, s1_error, truth), "estimates": estimates}


def summarise(estimate: np.ndarray, error: np.ndarray, truth: float) -> dict:
    """Bias, coverage and share of significant results."""
    reach = stats.t.ppf(0.975, DF) * error
    n, target = len(estimate), math.log(truth)
    held = np.abs(estimate - target) <= reach
    significant = np.abs(estimate) > reach
    return {
        "trials": n,
        "plantedRatio": number(truth, 3),
        "meanRatio": number(math.exp(estimate.mean()), 3),
        "bias": number(estimate.mean() - target, 4),
        "biasError": number(estimate.std(ddof=1) / math.sqrt(n), 4),
        "spread": number(estimate.std(ddof=1), 4),
        "meanError": number(error.mean(), 4),
        "coverage": share(held),
        "significant": share(significant),
    }


def share(hits: np.ndarray) -> dict:
    """A share with its own 95% interval (Wilson): so many trials can only say so much."""
    low, high = stats.binomtest(int(hits.sum()), len(hits)).proportion_ci(method="wilson")
    return {"percent": number(100 * hits.mean(), 1), "low": number(100 * low, 1), "high": number(100 * high, 1)}


def simulate(effect: float, visits: np.ndarray, cell_sd: float, carry: float, rng: np.random.Generator, simulations: int = SIMULATIONS):
    """Hospital-period means drawn directly, analysed as check S1. ``carry`` is how much of a month's change stays the next month."""
    app = (np.arange(PERIODS)[None, :] >= np.arange(1, SITES + 1)[:, None]).astype(float)
    drift = np.empty((simulations, SITES, PERIODS))
    drift[:, :, 0] = rng.normal(0, cell_sd, (simulations, SITES))
    for t in range(1, PERIODS):
        drift[:, :, t] = carry * drift[:, :, t - 1] + math.sqrt(1 - carry**2) * rng.normal(0, cell_sd, (simulations, SITES))
    y = effect * app + drift + rng.normal(0, 1, drift.shape) * VISIT_SD / np.sqrt(visits)[:, None]

    def centred(m: np.ndarray) -> np.ndarray:
        return m - m.mean(axis=-1, keepdims=True) - m.mean(axis=-2, keepdims=True) + m.mean(axis=(-1, -2), keepdims=True)

    x, y = centred(app), centred(y)
    size = (x**2).sum()
    estimate = (x * y).sum(axis=(1, 2)) / size
    rest = ((y - estimate[:, None, None] * x) ** 2).sum(axis=(1, 2))
    return estimate, np.sqrt(rest / DF / size)


def power() -> dict:
    rng = np.random.default_rng(20270226)
    critical = stats.t.ppf(0.975, DF)
    per_period = np.array(VISITS_PER_DAY) * 30

    def significant(ratio: float, part: float, cell_sd: float) -> float:
        estimate, error = simulate(math.log(ratio), per_period * part, cell_sd, 0, rng)
        return number(100 * np.mean(np.abs(estimate / error) > critical), 0)

    def smallest(part: float, cell_sd: float) -> float:
        """The effect with 80% power, from the standard error of the design."""
        _, error = simulate(0, per_period * part, cell_sd, 0, rng)
        return number(math.exp(-(critical + stats.t.ppf(0.8, DF)) * math.sqrt(np.mean(error**2))), 3)

    return {
        "simulations": SIMULATIONS,
        "ratios": RATIOS,
        "rows": [{"share": title, "cellSd": sd, "power": [significant(r, part, sd) for r in RATIOS], "smallest": smallest(part, sd)}
                 for sd in (CELL_SD, 2 * CELL_SD) for title, part in SHARES.items()],
    }


def harder() -> list[dict]:
    """Coverage when a hospital's change in one month carries over to the next, which the main model does not know."""
    rng = np.random.default_rng(20270227)
    rows = []
    for carry in (0.0, 0.3, 0.6, 0.9):
        estimate, error = simulate(math.log(PLANTED), np.array(VISITS_PER_DAY) * 30 / 20, CELL_SD, carry, rng)
        rows.append({"carry": carry, "coverage": share(np.abs(estimate - math.log(PLANTED)) <= stats.t.ppf(0.975, DF) * error)})
    return rows


def main() -> None:
    parser = argparse.ArgumentParser(prog="study.method")
    parser.add_argument("effect", type=Path)
    parser.add_argument("none", type=Path)
    parser.add_argument("fresh", type=Path, help="more trials with the effect, from seeds that no earlier step has used")
    parser.add_argument("out", type=Path)
    args = parser.parse_args()
    result = {"label": LABEL, "plan": PLAN_VERSION, "effect": score(args.effect, PLANTED), "noEffect": score(args.none, 1.0), "fresh": score(args.fresh, PLANTED),
              "harder": harder(), "power": power()}
    (args.out / "method.json").write_text(json.dumps(result, indent=1) + "\n", encoding="utf-8", newline="\n")
    for name in ("effect", "noEffect", "fresh"):
        print(name, {k: v for k, v in result[name].items() if k != "estimates"})
    print(result["harder"])
    for row in result["power"]["rows"]:
        print(row)


if __name__ == "__main__":
    main()
