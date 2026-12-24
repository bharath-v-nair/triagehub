import json
from pathlib import Path

import pandas as pd
import pytest

from study import freeze
from study.clean import study_set
from study.results import _share, build, hidden, number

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
    shown += [row[g]["events"] for row in results["secondary"] for g in ("control", "triagehub")]
    assert all(n is None or n == 0 or n >= 5 for n in shown)


def test_few_events_give_counts_without_a_model(visit):
    data, _ = study_set(pd.DataFrame([visit(disposition="absconded", first_doctor_at=None) for _ in range(6)] + [visit(site_mode="triagehub", period_index=1)]))
    row = _share("left_unseen", "x", data)
    assert (row["control"]["events"], row["difference"], row["p"]) == (6, None, None)


def test_rounding_and_hiding():
    assert (number(-0.0001, 2), number(float("nan"), 2), number(1.2345, 3)) == (0.0, None, 1.234)
    assert [hidden(n) for n in (0, 1, 4, 5)] == [0, None, None, 5]
