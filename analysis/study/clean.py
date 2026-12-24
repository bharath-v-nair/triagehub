"""Who is counted (§3) and the outcomes of each visit (§4)."""

import numpy as np
import pandas as pd

GROUPS = ("control", "triagehub")

# What can be true of a person at all: the limits of the data checks (docs/lld/phase-2.md §4).
VITALS = {"respiratory_rate": (0, 100), "spo2": (0, 100), "heart_rate": (0, 300), "systolic_bp": (0, 300), "temperature_c": (25, 45)}

LATE_MINUTES = 60
DUPLICATE_MINUTES = 30
SETTLING_DAYS = 7
SHORTEST = 0.5


def _minutes(later: pd.Series, earlier: pd.Series) -> pd.Series:
    return (later - earlier).dt.total_seconds() / 60


def study_set(visits: pd.DataFrame) -> tuple[pd.DataFrame, list[dict]]:
    """The study set with its outcomes, and the flow table. A visit in no period of the plan has no group."""
    v = visits.copy()
    for column in ("arrived_at", "triaged_at", "received_at"):
        v[column] = pd.to_datetime(v[column])
    if "source" not in v:  # a freeze from before the paper forms
        v["source"] = "app"
    # Once the hospital has answered, the visit is a confirmed double (left out below) or a real second visit.
    answered = v["resolved_checks"].fillna("").str.split(";").map(lambda checks: "duplicate_registration" in checks)
    v["suspected_duplicate"] = _suspected_duplicates(v) & ~answered
    group = v["site_mode"].where(v["site_mode"].isin(GROUPS) & v["period_index"].notna(), "none")
    flow = []

    def step(code: str, title: str, rows: pd.Series) -> None:
        counts = group[rows].value_counts()
        flow.append({"code": code, "title": title, "total": int(rows.sum())} | {g: int(counts.get(g, 0)) for g in GROUPS})

    keep = pd.Series(True, index=v.index)
    step("freeze", "Visits in the data freeze", keep)
    for code, title, leave_out in (
        ("duplicate", "Left out: confirmed second registration", v["duplicate_confirmed"] == 1),
        ("no_period", "Left out: not in the study schedule", group == "none"),
        ("brought_dead", "Left out: dead on arrival", v["brought_dead"] == 1),
    ):
        step(code, title, keep & leave_out)
        keep &= ~leave_out
    step("study", "Study set", keep)
    no_arrival = v["arrived_at"].isna()  # only a paper form can leave it blank
    untriaged, impossible = v["triaged_at"].isna() & ~no_arrival, v["triaged_at"] < v["arrived_at"]
    if (keep & no_arrival).any():
        step("no_arrival_time", "No arrival time", keep & no_arrival)
    step("no_time", "No triage time", keep & untriaged)
    step("impossible_time", "Triage time before the arrival", keep & impossible)
    step("main", "Main outcome set", keep & ~no_arrival & ~untriaged & ~impossible)

    v = v[keep].copy()
    v["period"] = v["period_index"].astype(int)
    v["app"] = (v["site_mode"] == "triagehub").astype(int)
    minutes = _minutes(v["triaged_at"], v["arrived_at"])
    v["minutes"] = minutes.where(minutes >= 0).clip(lower=SHORTEST)
    v["log_minutes"] = np.log(v["minutes"])
    v["triaged"] = v["triage_count"] > 0  # not "has a time": a site can say that a time was wrong without giving the right one
    possible = [v[name].between(low, high) for name, (low, high) in VITALS.items()]
    v["complete"] = np.logical_and.reduce(possible)
    v["left_unseen"] = (v["disposition"] == "absconded") & v["first_doctor_at"].isna()
    v["lowered_no_reason"] = v["override_reason_missing"] == 1  # empty on a paper form: not known
    v["late"] = (v["source"] == "app") & (_minutes(v["received_at"], v["triaged_at"]) > LATE_MINUTES)  # a paper form is always keyed in later
    v["settling"] = _settling(v)
    v["age_group"] = v["age_band"].map(_age_group, na_action="ignore")
    v["arrival_way"] = v["mode_of_arrival"].map({"walk_in": "walk-in", "ambulance": "ambulance"}).fillna("other")
    v["time_of_day"] = np.where(v["arrived_at"].dt.hour.between(8, 19), "day", "night")
    v["time_of_day"] = v["time_of_day"].where(v["arrived_at"].notna())
    return v, flow


def _suspected_duplicates(v: pd.DataFrame) -> pd.Series:
    """The duplicate check of the application: the same person at the same site again within 30 minutes."""
    ordered = v.sort_values(["arrived_at", "research_id"])
    before = ordered.groupby(["person_id", "site"])["arrived_at"].shift()
    return (_minutes(ordered["arrived_at"], before) <= DUPLICATE_MINUTES).reindex(v.index)


def _settling(v: pd.DataFrame) -> pd.Series:
    day = pd.to_datetime(v["day"])
    # Every period starts on the same day at all sites, so the first day seen anywhere in the period is its start.
    starts = day.groupby(v["period"]).min()
    first_period = v["period"].where(v["app"] == 1).groupby(v["site"]).transform("min")
    since = (day - pd.to_datetime(first_period.map(starts))).dt.days
    return (v["app"] == 1) & (since < SETTLING_DAYS)


def _age_group(band: str) -> str:
    start = int(band.rstrip("+").split("-")[0])
    return "under 15" if start < 15 else "15 to 59" if start < 60 else "60 and over"
