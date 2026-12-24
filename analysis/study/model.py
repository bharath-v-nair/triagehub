"""The models of §5, §6 and §8. An effect is TriageHub against control."""

import itertools
import warnings
from dataclasses import dataclass

import numpy as np
import pandas as pd
import statsmodels.api as sm
from scipy import stats
from statsmodels.regression.mixed_linear_model import MixedLM
from statsmodels.tools.sm_exceptions import ConvergenceWarning


# Tried in this order until one converges. The last two need no slope, so they also work when a variance is close to zero.
OPTIMISERS = ["bfgs", "lbfgs", "powell", "nm"]


@dataclass(frozen=True)
class Effect:
    estimate: float
    error: float
    df: int

    @property
    def interval(self) -> tuple[float, float]:
        reach = stats.t.ppf(0.975, self.df) * self.error
        return self.estimate - reach, self.estimate + reach

    @property
    def p(self) -> float:
        return float(2 * stats.t.sf(abs(self.estimate / self.error), self.df))


@dataclass(frozen=True)
class MixedResult:
    effect: Effect
    control_log: float  # the control mean with every period weighted equally
    site_variance: float
    cell_variance: float
    residual_variance: float


def _design(sites: np.ndarray, periods: np.ndarray, app: np.ndarray, fixed_sites: bool) -> np.ndarray:
    """The effect is the first column; then every period, then (when fixed) every site but the first."""
    columns = [app.astype(float)] + [(periods == p).astype(float) for p in np.unique(periods)]
    if fixed_sites:
        columns += [(sites == s).astype(float) for s in np.unique(sites)[1:]]
    return np.column_stack(columns)


def _cell_df(data: pd.DataFrame) -> int:
    """Hospital-periods, less one for each hospital, each period step and the effect: 56 - 7 - 7 - 1 = 41 in the full design."""
    cells = data.groupby(["site", "period"]).ngroups
    return cells - data["site"].nunique() - (data["period"].nunique() - 1) - 1


def mixed(data: pd.DataFrame, effect_by_site: bool = False) -> MixedResult:
    """§5: random hospital and hospital-in-period, fixed periods, REML, t interval. §8 S7 adds a random effect per hospital."""
    data = data.sort_values(["site", "period"], kind="stable")
    sites, periods, app = (data[c].to_numpy() for c in ("site", "period", "app"))
    y = data["log_minutes"].to_numpy()
    if not np.isfinite(y).all():
        raise ValueError("The main model needs a time on every row")
    names, levels = np.unique(sites), np.unique(periods)
    rows = [sites == s for s in names]

    def component(parts: list[np.ndarray]) -> tuple[list, list]:
        return parts, [[str(i) for i in range(p.shape[1])] for p in parts]

    cells = [np.column_stack([(periods[r] == p).astype(float) for p in levels if (periods[r] == p).any()]) for r in rows]
    parts = {"cell": component(cells)}
    if effect_by_site:
        parts["slope"] = component([app[r].astype(float)[:, None] for r in rows])
    order = sorted(parts)
    components = sm.regression.mixed_linear_model.VCSpec(order, [parts[k][1] for k in order], [parts[k][0] for k in order])
    with warnings.catch_warnings():
        # A variance of zero is a valid answer (hospitals can be alike); a fit that did not converge is refused below.
        warnings.simplefilter("ignore", ConvergenceWarning)
        fit = MixedLM(y, _design(sites, periods, app, fixed_sites=False), groups=sites, exog_re=np.ones((len(y), 1)), exog_vc=components).fit(
            reml=True, method=OPTIMISERS)
    if not fit.converged:
        raise RuntimeError("The mixed model did not converge")
    variances = dict(zip(order, fit.vcomp))
    df = len(names) - 1 if effect_by_site else _cell_df(data)
    return MixedResult(Effect(float(fit.fe_params[0]), float(fit.bse_fe[0]), df), float(np.mean(fit.fe_params[1:])),
                       float(fit.cov_re[0, 0]), float(variances["cell"]), float(fit.scale))


def summaries(data: pd.DataFrame, outcome: str, weighted: bool) -> Effect:
    """A regression on hospital-period means with fixed hospitals and periods: §6 weighted by visits, §8 S1 with equal weights."""
    cells = data.groupby(["site", "period", "app"], as_index=False)[outcome].agg(["mean", "size"])
    x = _design(cells["site"].to_numpy(), cells["period"].to_numpy(), cells["app"].to_numpy(), fixed_sites=True)
    fit = sm.WLS(cells["mean"].to_numpy(), x, weights=cells["size"].to_numpy(dtype=float) if weighted else np.ones(len(cells))).fit()
    return Effect(float(fit.params[0]), float(fit.bse[0]), int(fit.df_resid))


def permutation_p(data: pd.DataFrame, outcome: str = "log_minutes") -> tuple[float, int]:
    """§8 S2: the share of all orders of the hospitals whose S1 effect is at least as large as the one seen."""
    means = data.pivot_table(index="site", columns="period", values=outcome, aggfunc="mean").to_numpy()
    app = data.pivot_table(index="site", columns="period", values="app", aggfunc="max").to_numpy()
    if np.isnan(means).any():
        raise ValueError("The permutation test needs visits in every hospital-period")

    def centred(m: np.ndarray) -> np.ndarray:
        return m - m.mean(axis=0, keepdims=True) - m.mean(axis=1, keepdims=True) + m.mean()

    # Taking out hospital and period means gives the regression coefficient of S1; its lower part is the same for every order.
    y, x = centred(means), centred(app)
    share = x @ y.T
    orders = np.array(list(itertools.permutations(range(len(means)))))
    seen = np.trace(share)
    effects = share[orders, np.arange(len(means))].sum(axis=1)
    return float(np.mean(np.abs(effects) >= abs(seen) - 1e-12)), len(orders)
