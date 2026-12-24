import json
import math
from pathlib import Path

import numpy as np
import pytest

from study.method import PLANTED, fit_trial, harder, power, share, simulate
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
    estimate, error = fit_trial(tmp_path / "trial-1.csv")
    assert abs(estimate - math.log(PLANTED)) < 3 * error < 0.2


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


def test_the_simulated_parts_give_the_committed_numbers():
    assert harder() == RESULT["harder"]
    assert json.loads(json.dumps(power())) == RESULT["power"]


def test_a_share_shows_how_sure_it_is():
    assert share(np.array([True] * 95 + [False] * 5)) == {"percent": 95.0, "low": 88.8, "high": 97.8}
