"""Every number of the study results, as one plain structure. The screen and the report read only this."""

import math

import numpy as np
import pandas as pd

from study import LABEL, PAPER_PLAN_VERSION, PLAN_VERSION
from study.clean import GROUPS, VITALS, study_set
from study.freeze import Freeze
from study.model import Effect, mixed, permutation_p, summaries

SMALL = 5
FEWEST_EVENTS = 10
SUBGROUPS = (
    ("zone", "Zone at first triage", ("red", "yellow", "green")),
    ("age_group", "Age", ("under 15", "15 to 59", "60 and over")),
    ("arrival_way", "Way of arrival", ("walk-in", "ambulance", "other")),
    ("time_of_day", "Time of arrival", ("day", "night")),
)
SECONDARY = (
    ("complete", "All five vital signs recorded and possible", "triaged"),
    ("left_unseen", "Left without being seen", "ending"),
    ("lowered_no_reason", "Zone lowered without a reason", "reason"),
)



def number(value: float, digits: int) -> float | None:
    """Rounded, so that a last digit that differs between two computers does not change the file. Never minus zero."""
    return None if value is None or not math.isfinite(value) else round(float(value), digits) + 0.0


def hidden(count: int) -> int | None:
    """A count of 1 to 4 people is not shown (ADR 0033, small groups)."""
    return None if 0 < count < SMALL else int(count)


def as_ratio(effect: Effect) -> dict:
    low, high = effect.interval
    return {"ratio": number(np.exp(effect.estimate), 3), "low": number(np.exp(low), 3), "high": number(np.exp(high), 3), "p": number(effect.p, 4), "df": effect.df}


def build(freeze: Freeze) -> dict:
    data, flow = study_set(freeze.visits)
    timed = data[data["minutes"].notna()]
    triaged = data[data["triaged"]]
    main = mixed(timed)
    control = math.exp(main.control_log)
    return {
        "label": LABEL,
        "plan": PAPER_PLAN_VERSION if (data["source"] == "paper").any() else PLAN_VERSION,
        "freeze": freeze.info,
        "flow": flow,
        "main": as_ratio(main.effect) | {
            "visits": len(timed),
            "controlMinutes": number(control, 1),
            "triagehubMinutes": number(control * math.exp(main.effect.estimate), 1),
            "siteSd": number(math.sqrt(main.site_variance), 3),
            "cellSd": number(math.sqrt(main.cell_variance), 3),
            "residualSd": number(math.sqrt(main.residual_variance), 3),
        },
        "cells": _cells(timed),
        "secondary": _secondary(data),
        "sensitivity": _sensitivity(data, timed),
        "subgroups": [_subgroup(timed, column, title, level) for column, title, levels in SUBGROUPS for level in levels],
        # On the same visits as the subgroups and the triage outcomes: a difference between two tables would show a hidden count.
        "characteristics": _characteristics(timed),
        "endings": _counts(triaged, "disposition", sorted(data["disposition"].dropna().unique())),
        "quality": _quality(data, triaged, freeze.queries),
    }


def _groups(data: pd.DataFrame):
    return ((g, data[data["site_mode"] == g]) for g in GROUPS)


def _cells(timed: pd.DataFrame) -> list[dict]:
    return [{"site": site, "period": int(period), "mode": mode, "visits": len(rows), "medianMinutes": number(rows["minutes"].median(), 1)}
            for (site, period, mode), rows in timed.groupby(["site", "period", "site_mode"])]


def _share(code: str, title: str, base: pd.DataFrame) -> dict:
    """§6: a difference in percentage points. With few events the counts stand alone."""
    if any(rows.empty for _, rows in _groups(base)):
        return {"code": code, "title": title, "notAvailable": "In one group there is no visit for which this is known."}
    row = {"code": code, "title": title}
    for group, rows in _groups(base):
        events = hidden(int(rows[code].sum()))
        row[group] = {"events": events, "base": len(rows), "percent": None if events is None else number(100 * events / len(rows), 1)}
    events = base[base[code]]
    row["allSuspectedDuplicates"] = bool(len(events) and events["suspected_duplicate"].all())
    if len(events) < FEWEST_EVENTS:
        return row | {"difference": None, "low": None, "high": None, "p": None}
    effect = summaries(base.assign(**{code: base[code].astype(float)}), code, weighted=True)
    low, high = effect.interval
    return row | {"difference": number(100 * effect.estimate, 1), "low": number(100 * low, 1), "high": number(100 * high, 1), "p": number(effect.p, 4)}


def _secondary(data: pd.DataFrame) -> list[dict]:
    triaged = data[data["triaged"]]
    # A paper form has no place for a reason, so it is not known if one is missing (§4).
    # Its outcome comes from the hospital's register: blank means not known. In the app it means not yet.
    bases = {"triaged": triaged, "reason": triaged[triaged["override_reason_missing"].notna()], "ending": data[(data["source"] == "app") | data["disposition"].notna()]}
    return [_share(code, title, bases[base]) for code, title, base in SECONDARY] + [_retriage(data)]


def _retriage(data: pd.DataFrame) -> dict:
    """§4: one row for each re-triage that came due. A visit with an unknown due time is left out."""
    code, title = "retriage_on_time", "Re-triage on time (of re-triages due)"
    known = data[data["retriage_due"].notna()]
    due = known.loc[known.index.repeat(known["retriage_due"].astype(int))]
    due = due.assign(**{code: due.groupby(level=0).cumcount() < due[code]})
    if any(rows.empty for _, rows in _groups(due)):
        return {"code": code, "title": title, "notAvailable": "In one group no re-triage came due."}
    # One patient can have many re-triages, so the small-count rule looks at the patients behind the counts.
    if any(hidden(rows.loc[rows[code] == done, "person_id"].nunique()) is None for _, rows in _groups(due) for done in (True, False)):
        return {"code": code, "title": title, "notAvailable": "Fewer than 5 patients stand behind one of the counts."}
    return _share(code, title, due)


def _sensitivity(data: pd.DataFrame, timed: pd.DataFrame) -> list[dict]:
    def row(code: str, title: str, visits: int, effect: Effect) -> dict:
        return {"code": code, "title": title, "visits": visits} | as_ratio(effect)

    kept = {
        ("S3", "Without the first 7 days after each switch"): timed[~timed["settling"]],
        ("S4", "Without suspected duplicates"): timed[~timed["suspected_duplicate"]],
        ("S5", "Without triages entered over 60 minutes late"): timed[~timed["late"]],
        ("S6", "Missing times set to a long wait"): _long_waits(data),
    }
    p, orders = permutation_p(timed)
    summary = summaries(timed, "log_minutes", weighted=False)
    return [
        row("S1", "Hospital-period summaries", len(timed), summary),
        {"code": "S2", "title": "Permutation test", "visits": len(timed), "ratio": number(np.exp(summary.estimate), 3), "low": None, "high": None, "p": number(p, 4), "orders": orders},
        *(row(code, title, len(rows), mixed(rows).effect) for (code, title), rows in kept.items()),
        row("S7", "Effect may differ by hospital", len(timed), mixed(timed, effect_by_site=True).effect),
    ]


def _long_waits(data: pd.DataFrame) -> pd.DataFrame:
    """§7: a visit with no valid time gets the 95th percentile of its own hospital-period."""
    data = data[data["arrived_at"].notna()]  # a blank on a paper form says nothing about the wait
    long = data.groupby(["site", "period"])["minutes"].transform(lambda m: m.quantile(0.95))
    return data.assign(log_minutes=np.log(data["minutes"].fillna(long)))


def _subgroup(timed: pd.DataFrame, column: str, title: str, level: str) -> dict:
    rows = timed[timed[column] == level]
    return {"group": title, "level": level} | {g: hidden(len(r)) for g, r in _groups(rows)} | as_ratio(mixed(rows).effect)


def _counts(data: pd.DataFrame, column: str, levels) -> list[dict]:
    """The people at each level. One hidden count could be found from the total, so the next smallest is hidden with it."""
    table = [{"level": level} | {g: int((r[column] == level).sum()) for g, r in _groups(data)} for level in levels]
    for g in GROUPS:
        small = [row for row in table if hidden(row[g]) is None]
        others = sorted((row for row in table if row[g] >= SMALL), key=lambda row: row[g])
        for row in small + (others[:1] if len(small) == 1 else []):
            row[g] = None
    return table


def _characteristics(data: pd.DataFrame) -> list[dict]:
    known = data.assign(age_group=data["age_group"].fillna("not known"))
    groups = (("sex", "Sex", ("female", "male", "other")), ("age_group", "Age", ("under 15", "15 to 59", "60 and over", "not known")),
              ("arrival_way", "Way of arrival", ("walk-in", "ambulance", "other")), ("zone", "Zone at first triage", ("red", "yellow", "green")))
    return [{"group": title} | row for column, title, levels in groups for row in _counts(known, column, levels)]


def _quality(data: pd.DataFrame, triaged: pd.DataFrame, queries: pd.DataFrame) -> dict:
    """Counts of data faults are exact: they count records, not patient features (ADR 0033)."""
    def fault(title: str, base: pd.DataFrame, faults: pd.Series) -> dict:
        return {"title": title} | {g: {"faults": int(faults[r.index].sum()), "base": len(r)} for g, r in _groups(base)}

    in_app = triaged[triaged["source"] == "app"]  # a paper form is always keyed in later, and has one examination
    names = {"respiratory_rate": "Respiratory rate", "spo2": "Oxygen saturation", "heart_rate": "Heart rate", "systolic_bp": "Systolic pressure", "temperature_c": "Temperature"}
    return {
        "faults": [
            fault("Triage time missing", data, data["triaged_at"].isna()),
            *(fault(f"{names[v]} missing or impossible", triaged, ~triaged[v].between(*limits)) for v, limits in VITALS.items()),
            fault("Triage entered over 60 minutes late", in_app, in_app["late"]),
            fault("Time of the next triage not stored", in_app, in_app["retriage_due"].isna()),
        ],
        "queries": len(queries),
        "openQueries": int((queries["status"] != "closed").sum()),
    }
