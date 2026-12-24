import itertools
import json
import math
from pathlib import Path

import numpy as np
import pytest

from study.method import PLANTED, VISITS_PER_DAY, fit_trial, harder, power, share, simulate, summarise
from study.model import summaries

RESULT = json.loads((Path(__file__).parent.parent / "results" / "method.json").read_text(encoding="utf-8"))


def test_a_trial_file_is_analysed_as_the_main_analysis_does(tmp_path):
    rows = ["site,period_index,site_mode,arrived_at,triaged_at"]
    rng = np.random.default_rng(3)
    for site in range(1, 8):
        for period in range(8):
            app = period >= site
            for minutes in np.exp(rng.normal(math.log(11 if app else 24), 0.4, 30)):
                rows.append(f"S0{site},{period},{'triagehub' if app else 'control'},2026-07-01T10:00:00+05:30,"
                            f"2026-07-01T{10 + int(minutes) // 60}:{int(minutes) % 60:02}:{int(minutes * 60) % 60:02}+05:30")
    (tmp_path / "trial-1.csv").write_text("\n".join(rows) + "\n")
    estimate, error, s1_estimate, s1_error = fit_trial(tmp_path / "trial-1.csv")
    assert abs(estimate - math.log(PLANTED)) < 3 * error < 0.2
    assert abs(s1_estimate - math.log(PLANTED)) < 3 * s1_error < 0.25
    assert s1_estimate != estimate


def test_the_score_gives_the_bias_the_coverage_and_the_significant_share():
    scored = summarise(np.log([0.5, 0.5, 0.9, 0.5]), np.full(4, 0.1), 0.5)
    assert (scored["trials"], scored["coverage"]["percent"], scored["significant"]["percent"]) == (4, 75.0, 75.0)
    assert scored["bias"] == pytest.approx(math.log(0.9 / 0.5) / 4, abs=1e-4)


def test_the_fast_simulation_uses_the_estimate_and_the_error_of_check_s1(trial):
    """The same formula, on means that both can read: one simulated trial written out as one visit per hospital-period."""
    import pandas as pd

    app = np.array([[int(p >= s) for p in range(8)] for s in range(1, 8)])
    rng = np.random.default_rng(5)
    seen = {}
    original = rng.normal

    def spy(*args, **kwargs):
        seen.setdefault("draws", []).append(original(*args, **kwargs))
        return seen["draws"][-1]

    class Spy:
        normal = staticmethod(spy)

    estimate, error = simulate(-0.3, np.full(7, 1e12), 0.1, 0, Spy(), simulations=1)
    y = -0.3 * app + np.stack([seen["draws"][0][0], *[d[0] for d in seen["draws"][1:8]]], axis=1)
    data = pd.DataFrame([(f"S{s}", p, app[s, p], y[s, p]) for s in range(7) for p in range(8)], columns=["site", "period", "app", "log_minutes"])
    expected = summaries(data, "log_minutes", weighted=False)
    assert (estimate[0], error[0]) == (pytest.approx(expected.estimate, abs=1e-6), pytest.approx(expected.error, abs=1e-6))


def test_the_committed_method_check_keeps_the_limits_fixed_in_the_plan():
    """§10. The trials themselves are too many for CI; README.md says how to run them."""
    effect, none = RESULT["effect"], RESULT["noEffect"]
    assert effect["trials"] == none["trials"] == 200
    assert abs(effect["bias"]) <= 0.01
    assert 92 <= effect["coverage"]["percent"] <= 98
    assert 2 <= none["significant"]["percent"] <= 8


def test_fresh_seeds_confirm_a_small_bias_that_check_s1_does_not_have():
    """docs/research/method-check.md explains it: the demo hospitals always switch in the same order."""
    fresh = RESULT["fresh"]
    assert fresh["trials"] == 400
    assert -0.01 <= fresh["bias"] < -2 * fresh["biasError"]
    assert abs(fresh["s1"]["bias"]) < 2 * fresh["s1"]["biasError"]


def test_the_small_bias_comes_from_the_fixed_order_of_the_hospitals():
    """The main model's answer to hospital speeds alone, without any effect: the bias of §3 in method-check.md, and zero over all orders."""
    speeds = np.log([0.92, 1.06, 0.87, 1.12, 0.97, 1.09, 1.0])  # siteFactor in tools/Synthetic/parameters.yaml
    main = json.loads((Path(__file__).parent.parent / "results" / "results.json").read_text(encoding="utf-8"))["main"]
    site, period = (index.ravel() for index in np.indices((7, 8)))
    x = np.column_stack([period > site, *(period == p for p in range(8))]).astype(float)
    visits = np.array(VISITS_PER_DAY)[site] * 30 / 20
    v = main["siteSd"] ** 2 * (site[:, None] == site) + np.diag(main["cellSd"] ** 2 + main["residualSd"] ** 2 / visits)
    weighted = np.linalg.solve(v, x)
    effect = np.linalg.solve(x.T @ weighted, weighted.T)[0]
    bias = [effect @ np.array(order)[site] for order in itertools.permutations(speeds - speeds.mean())]
    assert bias[0] == pytest.approx(-0.0097, abs=2e-4)
    assert abs(bias[0] - RESULT["fresh"]["bias"]) < 2 * RESULT["fresh"]["biasError"]
    assert np.mean(bias) == pytest.approx(0, abs=1e-12)
    assert (min(bias), max(bias)) == (pytest.approx(-0.028, abs=1e-3), pytest.approx(0.028, abs=1e-3))


def test_the_simulated_parts_give_the_committed_numbers():
    assert harder() == RESULT["harder"]
    assert json.loads(json.dumps(power())) == RESULT["power"]


def test_a_share_shows_how_sure_it_is():
    assert share(np.array([True] * 95 + [False] * 5)) == {"percent": 95.0, "low": 88.8, "high": 97.8}
