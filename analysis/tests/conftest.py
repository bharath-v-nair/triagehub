import itertools

import numpy as np
import pandas as pd
import pytest


@pytest.fixture
def visit():
    """One plain visit as the freeze gives it; a test changes what it needs."""
    counter = itertools.count()

    def make(**changes) -> dict:
        n = next(counter)
        return {
            "source": "app", "research_id": f"v{n:04}", "person_id": f"p{n:04}", "site": "S01", "day": "2026-07-01", "arrived_at": "2026-07-01T10:00:00+05:30",
            "period_index": 0, "site_mode": "control", "mode_of_arrival": "walk_in", "sex": "female", "age_band": "30-34", "brought_dead": 0,
            "triaged_at": "2026-07-01T10:20:00+05:30", "received_at": "2026-07-01T10:20:10+05:30", "respiratory_rate": 16.0, "spo2": 98.0,
            "heart_rate": 80.0, "systolic_bp": 120.0, "temperature_c": 37.0, "zone": "green", "override_reason_missing": 0,
            "first_doctor_at": "2026-07-01T11:00:00+05:30", "disposition": "discharged", "duplicate_confirmed": 0, "triage_count": 1, "retriage_due": 0, "retriage_on_time": 0, "resolved_checks": None,
        } | changes

    return make


@pytest.fixture
def trial():
    """A stepped-wedge trial drawn from the model of §5, with a known effect on the log scale."""
    def make(effect: float, seed: int, visits: int = 40, site_sd: float = 0.1, cell_sd: float = 0.07, sd: float = 0.5) -> pd.DataFrame:
        rng = np.random.default_rng(seed)
        rows = []
        for site in range(1, 8):
            level = rng.normal(0, site_sd)
            for period in range(8):
                app = int(period >= site)
                mean = 3 + 0.02 * period + level + rng.normal(0, cell_sd) + effect * app
                rows += [(f"S{site:02}", period, app, y) for y in rng.normal(mean, sd, visits)]
        return pd.DataFrame(rows, columns=["site", "period", "app", "log_minutes"])

    return make
