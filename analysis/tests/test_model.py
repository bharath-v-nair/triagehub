import itertools

import numpy as np
import pytest
from statsmodels.formula.api import mixedlm, wls

from study.model import mixed, permutation_p, summaries


def test_the_mixed_model_recovers_a_known_effect_and_the_spread_between_hospital_periods(trial):
    result = mixed(trial(effect=-0.78, seed=1, visits=200))
    low, high = result.effect.interval
    assert low < -0.78 < high and high - low < 0.25
    assert result.effect.df == 41
    assert result.residual_variance == pytest.approx(0.25, rel=0.05)
    assert 0.03**2 < result.cell_variance < 0.12**2


def test_the_result_does_not_depend_on_the_order_of_the_rows(trial):
    data = trial(effect=-0.3, seed=2)
    assert mixed(data).effect.estimate == pytest.approx(mixed(data.sample(frac=1, random_state=3)).effect.estimate, abs=1e-6)


def test_a_spread_of_zero_between_hospitals_still_gives_a_result(trial):
    assert abs(mixed(trial(effect=0, seed=4, site_sd=0, cell_sd=0)).effect.estimate) < 0.15


@pytest.mark.filterwarnings("ignore")
def test_the_fit_equals_statsmodels_with_reml(trial):
    """statsmodels fits the same model on the visits. Maximum likelihood without the REML part differs by more than this tolerance."""
    data = trial(effect=-0.4, seed=11, visits=30)
    data = data.drop(data.index[data["site"].eq("S03")][::3])  # hospital-periods of unequal size
    ours = mixed(data)
    model = mixedlm("log_minutes ~ 0 + C(period) + app", data, groups="site", re_formula="1", vc_formula={"cell": "0 + C(period)"})
    theirs = model.fit(reml=True, method=["powell"], xtol=1e-10, ftol=1e-13)  # its own stopping rule ends 0.0002 too early
    assert ours.effect.estimate == pytest.approx(theirs.params["app"], abs=1e-6)
    assert ours.effect.error == pytest.approx(theirs.bse["app"], rel=2e-3)
    assert ours.cell_variance == pytest.approx(theirs.vcomp[0], rel=1e-4)
    without_reml = model.fit(reml=False, method=["powell"])
    assert abs(without_reml.bse["app"] / ours.effect.error - 1) > 0.02


def test_a_last_digit_that_differs_between_computers_does_not_change_the_result(trial):
    rng = np.random.default_rng(1)
    for by_site in (False, True):
        data = trial(effect=-0.8, seed=12, site_sd=0.02, cell_sd=0.01)
        fits = [mixed(data.assign(log_minutes=data["log_minutes"] * (1 + rng.choice([-1e-13, 1e-13], len(data)))), by_site).effect for _ in range(4)]
        assert max(f.interval[1] for f in fits) - min(f.interval[1] for f in fits) < 1e-6


def test_the_summaries_count_each_visit_when_weighted(trial):
    """The weighted regression on means equals the plain regression on visits, which has no weights to forget."""
    data = trial(effect=0.2, seed=13, visits=12)
    data = data.drop(data.index[data["site"].eq("S05")][::2])
    visits = wls("log_minutes ~ C(site) + C(period) + app", data).fit()
    assert summaries(data, "log_minutes", weighted=True).estimate == pytest.approx(visits.params["app"], abs=1e-9)
    assert abs(summaries(data, "log_minutes", weighted=False).estimate - visits.params["app"]) > 1e-3


def test_an_effect_that_may_differ_by_hospital_has_six_degrees_of_freedom(trial):
    assert mixed(trial(effect=-0.5, seed=5), effect_by_site=True).effect.df == 6


def test_a_row_with_no_time_is_refused(trial):
    data = trial(effect=0, seed=6)
    data.loc[0, "log_minutes"] = np.nan
    with pytest.raises(ValueError, match="time on every row"):
        mixed(data)


def test_the_permutation_test_equals_fitting_the_summaries_for_every_order(trial):
    data = trial(effect=-0.05, seed=7, visits=5)
    p, orders = permutation_p(data)
    assert orders == 5040
    seen = abs(summaries(data, "log_minutes", weighted=False).estimate)
    # The slow way, for some of the orders: move whole hospitals to another place in the schedule and fit again.
    names = sorted(data["site"].unique())
    some = list(itertools.permutations(range(7)))[::60]
    slow = []
    for order in some:
        switch = {name: order[i] + 1 for i, name in enumerate(names)}
        moved = data.assign(app=(data["period"] >= data["site"].map(switch)).astype(int))
        slow.append(abs(summaries(moved, "log_minutes", weighted=False).estimate) >= seen - 1e-9)
    assert abs(np.mean(slow) - p) < 0.12


def test_a_large_effect_is_the_most_extreme_order(trial):
    assert permutation_p(trial(effect=-0.8, seed=8))[0] == pytest.approx(1 / 5040)
