import math

import pandas as pd

from study.clean import study_set


def test_each_rule_of_the_flow_leaves_out_its_own_visits(visit):
    rows = [
        visit(), visit(duplicate_confirmed=1), visit(brought_dead=1, triaged_at=None, received_at=None), visit(period_index=None, site_mode=None),
        visit(triaged_at=None, received_at=None), visit(triaged_at="2026-07-01T09:59:00+05:30"),
        visit(site_mode="triagehub", period_index=1),
    ]
    data, flow = study_set(pd.DataFrame(rows))
    counts = {step["code"]: (step["control"], step["triagehub"], step["total"]) for step in flow}
    assert counts == {
        "freeze": (5, 1, 7), "duplicate": (1, 0, 1), "no_period": (0, 0, 1), "brought_dead": (1, 0, 1), "study": (3, 1, 4),
        "no_time": (1, 0, 1), "impossible_time": (1, 0, 1), "main": (1, 1, 2),
    }
    assert data["minutes"].notna().sum() == 2


def test_the_minutes_run_from_arrival_to_triage_and_a_zero_counts_as_half_a_minute(visit):
    data, _ = study_set(pd.DataFrame([visit(), visit(triaged_at="2026-07-01T10:00:00+05:30")]))
    assert data["minutes"].tolist() == [20, 0.5]
    assert data["log_minutes"].tolist() == [math.log(20), math.log(0.5)]


def test_complete_needs_five_vital_signs_that_a_person_can_have(visit):
    data, _ = study_set(pd.DataFrame([visit(), visit(spo2=100.0), visit(spo2=104.0), visit(temperature_c=None), visit(heart_rate=0.0)]))
    assert data["complete"].tolist() == [True, True, False, False, True]


def test_left_unseen_needs_no_doctor_contact(visit):
    data, _ = study_set(pd.DataFrame([visit(disposition="absconded", first_doctor_at=None), visit(disposition="absconded"), visit(first_doctor_at=None)]))
    assert data["left_unseen"].tolist() == [True, False, False]


def test_a_second_registration_within_30_minutes_is_suspected_at_the_same_site_only(visit):
    first = visit(person_id="p")
    rows = [first, visit(person_id="p", arrived_at="2026-07-01T10:30:00+05:30"), visit(person_id="p", arrived_at="2026-07-01T10:10:00+05:30", site="S02"),
            visit(person_id="p", arrived_at="2026-07-01T11:01:00+05:30"),
            visit(person_id="p", arrived_at="2026-07-01T11:05:00+05:30", triaged_at="2026-07-01T11:20:00+05:30", resolved_checks="late_entry;duplicate_registration")]
    data, _ = study_set(pd.DataFrame(rows))
    assert data["suspected_duplicate"].tolist() == [False, True, False, False, False]


def test_a_visit_whose_time_the_hospital_could_not_give_is_still_triaged(visit):
    data, _ = study_set(pd.DataFrame([visit(triaged_at=None, received_at=None), visit(triaged_at=None, received_at=None, triage_count=0), visit()]))
    assert data["triaged"].tolist() == [True, False, True]


def test_late_settling_age_and_time_of_day(visit):
    app = {"site_mode": "triagehub", "period_index": 1}
    data, _ = study_set(pd.DataFrame([
        visit(received_at="2026-07-01T11:20:01+05:30", age_band="10-14"), visit(received_at="2026-07-01T11:20:00+05:30", age_band="90+"),
        visit(**app, day="2026-07-31"), visit(**app, day="2026-08-06", arrived_at="2026-08-06T07:59:00+05:30", triaged_at="2026-08-06T08:10:00+05:30"),
        visit(**app, day="2026-08-07", age_band=None),
    ]))
    assert data["late"].tolist()[:2] == [True, False]
    assert data["settling"].tolist() == [False, False, True, True, False]
    assert data["age_group"].tolist()[:2] == ["under 15", "60 and over"] and pd.isna(data["age_group"].iloc[4])
    assert data["time_of_day"].tolist()[3] == "night"


def test_a_paper_visit_without_an_arrival_time_stays_in_the_study_set_and_has_its_own_step(visit):
    data, flow = study_set(pd.DataFrame([visit(), visit(source="paper", arrived_at=None), visit(source="paper", arrived_at=None, triaged_at=None)]))
    counts = {step["code"]: step["total"] for step in flow}
    assert (counts["study"], counts["no_arrival_time"], counts["no_time"], counts["main"]) == (3, 2, 0, 1)
    assert data["minutes"].notna().tolist() == [True, False, False] and data["time_of_day"].notna().tolist() == [True, False, False]
    assert "no_arrival_time" not in {step["code"] for step in study_set(pd.DataFrame([visit()]))[1]}


def test_a_paper_form_is_never_late(visit):
    late = {"received_at": "2026-07-09T10:00:00+05:30"}
    data, _ = study_set(pd.DataFrame([visit(**late), visit(**late, source="paper")]))
    assert data["late"].tolist() == [True, False]


def test_a_freeze_from_before_the_paper_forms_has_app_visits_only(visit):
    data, _ = study_set(pd.DataFrame([visit()]).drop(columns="source"))
    assert data["source"].tolist() == ["app"]
