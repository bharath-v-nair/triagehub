"""The models of §5, §6 and §8. An effect is TriageHub against control."""

import itertools
from dataclasses import dataclass

import numpy as np
import pandas as pd
import statsmodels.api as sm
from scipy import optimize, stats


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
    """§5: random hospital and hospital-in-period, fixed periods, REML, t interval. §8 S7 adds a random effect per hospital.

    Every fixed and random term is the same for all visits of a hospital-period. So its count, mean and inner spread hold all that
    the likelihood needs, and a fit takes milliseconds. A general program that works on the visits can stop at a wrong optimum when
    a variance is close to zero; the tests compare this one with statsmodels.
    """
    if not np.isfinite(data["log_minutes"]).all():
        raise ValueError("The main model needs a time on every row")
    cells = data.groupby(["site", "period", "app"], as_index=False)["log_minutes"].agg(["mean", "size", "var"])
    sites, app, size = cells["site"].to_numpy(), cells["app"].to_numpy(dtype=float), cells["size"].to_numpy(dtype=float)
    y, inner = cells["mean"].to_numpy(), float((cells["var"].fillna(0) * (size - 1)).sum())
    x = _design(sites, cells["period"].to_numpy(), app, fixed_sites=False)
    same_site = (sites[:, None] == sites[None, :]).astype(float)
    shapes = [same_site, np.eye(len(y))] + ([same_site * np.outer(app, app)] if effect_by_site else [])
    free = int(size.sum()) - x.shape[1]

    def solve(ratios: np.ndarray):
        """The best fixed terms for given spreads, each one relative to the spread between visits, and -2 log REML likelihood."""
        v = np.diag(1 / size) + sum(r**2 * shape for r, shape in zip(ratios, shapes))
        root = np.linalg.cholesky(v)
        xs, ys = np.linalg.solve(root, x), np.linalg.solve(root, y)
        information = xs.T @ xs
        beta = np.linalg.solve(information, xs.T @ ys)
        residual = (inner + float(((ys - xs @ beta) ** 2).sum())) / free
        deviance = free * np.log(residual) + 2 * np.log(np.diag(root)).sum() + np.linalg.slogdet(information)[1]
        return deviance, beta, information, residual

    # From several starts, and the best one counts: near zero the likelihood can have a second, lower top.
    starts = [np.full(len(shapes), start) for start in (0.01, 0.1, 0.5)]
    fits = [optimize.minimize(lambda r: solve(r)[0], start, method="Nelder-Mead", bounds=[(0, None)] * len(shapes),
                              options={"xatol": 1e-8, "fatol": 1e-10, "maxiter": 4000}) for start in starts]
    best = min(fits, key=lambda f: f.fun)
    if not best.success:
        raise RuntimeError("The mixed model did not converge")
    _, beta, information, residual = solve(best.x)
    error = float(np.sqrt(residual * np.linalg.inv(information)[0, 0]))
    df = len(np.unique(sites)) - 1 if effect_by_site else _cell_df(data)
    site_variance, cell_variance = (float(residual * r**2) for r in best.x[:2])
    return MixedResult(Effect(float(beta[0]), error, df), float(np.mean(beta[1:])), site_variance, cell_variance, float(residual))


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
