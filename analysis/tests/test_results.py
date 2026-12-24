import json
from pathlib import Path

import pandas as pd
import pytest

from study import freeze
from study.clean import study_set
from study.results import _counts, _retriage, _share, build, hidden, number

ROOT = Path(__file__).parent.parent


@pytest.fixture(scope="module")
def results():
    return build(freeze.read(ROOT / "freeze"))


def test_the_committed_results_come_from_the_committed_freeze(results):
    """Same freeze, same numbers. After a planned change run: python -m study freeze results"""
    assert json.loads((ROOT / "results" / "results.json").read_text(encoding="utf-8")) == results


def test_the_flow_adds_up(results):
    n = {step["code"]: step["total"] for step in results["flow"]}
    assert n["study"] == n["freeze"] - n["duplicate"] - n["no_period"] - n["brought_dead"]
    assert n["main"] == n["study"] - n["no_time"] - n["impossible_time"] == results["main"]["visits"] == sum(c["visits"] for c in results["cells"])
    assert len(results["cells"]) == 56


def test_every_result_carries_the_label_and_the_hash_of_its_data(results):
    assert results["label"] == "Demonstration on demo data"
    assert len(results["freeze"]["visitsSha256"]) == 64


def test_no_patient_count_of_one_to_four_is_in_the_results(results):
    shown = [row[g] for table in ("characteristics", "endings") for row in results[table] for g in ("control", "triagehub")]
    shown += [row[g]["events"] for row in results["secondary"] if "notAvailable" not in row for g in ("control", "triagehub")]
    assert all(n is None or n == 0 or n >= 5 for n in shown)


def test_a_hidden_count_cannot_be_found_by_subtraction(results, visit):
    rows = [visit(sex="male")] * 9 + [visit(sex="female")] * 7 + [visit(sex="other")] * 2 + [visit(site_mode="triagehub", period_index=1)]
    data, _ = study_set(pd.DataFrame([row | {"research_id": str(i), "person_id": str(i)} for i, row in enumerate(rows)]))
    assert [row["control"] for row in _counts(data, "sex", ("male", "female", "other"))] == [9, None, None]
    # The tables of features and of subgroups count the same visits.
    size = {(row["group"], row["level"]): (row["control"], row["triagehub"]) for row in results["characteristics"]}
    for row in results["subgroups"]:
        if row["group"] != "Time of arrival":
            assert size[row["group"], row["level"]] == (row["control"], row["triagehub"])


def test_re_triages_on_time_are_counted_by_re_triage_not_by_visit(visit):
    trial = [visit(site=site, period_index=period, site_mode=mode, retriage_due=due, retriage_on_time=done)
             for site in ("S01", "S02") for period, mode, due, done in ((0, "control", 3, 2), (1, "triagehub" if site == "S01" else "control", 4, 3)) for _ in range(5)]
    data, _ = study_set(pd.DataFrame([*trial, visit(), visit(retriage_due=None, retriage_on_time=None)]))
    row = _retriage(data)
    assert row["control"] == {"events": 35, "base": 50, "percent": 70.0}
    assert row["triagehub"] == {"events": 15, "base": 20, "percent": 75.0}


@pytest.mark.parametrize("control", [{"retriage_due": 0}, {"retriage_due": None, "retriage_on_time": None}])
def test_with_no_re_triage_due_in_a_group_the_outcome_is_not_available(visit, control):
    other = [visit(site_mode="triagehub", period_index=1, retriage_due=2, retriage_on_time=1) for _ in range(6)]
    data, _ = study_set(pd.DataFrame([visit(**control), *other]))
    assert "no re-triage" in _retriage(data)["notAvailable"]


def test_many_re_triages_of_a_few_patients_are_not_shown(visit):
    rows = [visit(retriage_due=9, retriage_on_time=6)] + [visit(site_mode="triagehub", period_index=1, retriage_due=2, retriage_on_time=1) for _ in range(6)]
    data, _ = study_set(pd.DataFrame(rows))
    assert "Fewer than 5 patients" in _retriage(data)["notAvailable"]


def test_few_events_give_counts_without_a_model(visit):
    data, _ = study_set(pd.DataFrame([visit(disposition="absconded", first_doctor_at=None) for _ in range(6)] + [visit(site_mode="triagehub", period_index=1)]))
    row = _share("left_unseen", "x", data)
    assert (row["control"]["events"], row["difference"], row["p"]) == (6, None, None)


def test_rounding_and_hiding():
    assert (number(-0.0001, 2), number(float("nan"), 2), number(1.2345, 3)) == (0.0, None, 1.234)
    assert [hidden(n) for n in (0, 1, 4, 5)] == [0, None, None, 5]
