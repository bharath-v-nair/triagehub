import copy
import json
import re
from pathlib import Path

import pytest

from study import PAPER_PLAN_VERSION
from study.report import BANNER, build, headline, meaning, others, recovery, spread, wedge

RESULTS = Path(__file__).parent.parent / "results"
NUMBERS = json.loads((RESULTS / "results.json").read_text(encoding="utf-8"))
METHOD = json.loads((RESULTS / "method.json").read_text(encoding="utf-8"))


def words(html: str) -> str:
    return re.sub(r"\s+", " ", re.sub(r"<[^>]+>", " ", re.sub(r"<style>.*?</style>", "", html, flags=re.S)))


def test_the_committed_report_is_made_from_the_committed_results():
    assert build(NUMBERS, METHOD) == (RESULTS / "report.html").read_text(encoding="utf-8")


def test_the_first_page_and_every_footer_say_that_this_is_demo_data():
    html = build(NUMBERS, METHOD)
    cover = html[html.index('<header class="cover">'):html.index("</header>")]
    assert BANNER in cover and "Nobody ran this study" in cover
    assert f"<footer>{BANNER}</footer>" in html
    assert f'@bottom-left{{content:"{BANNER}"' in html


def test_the_report_names_no_hospital_or_body_and_loads_nothing():
    html = build(NUMBERS, METHOD)
    assert not re.search(r"ICMR|GMC|Government|Thiruvananthapuram|Kerala", html)
    assert re.findall(r'(?:src|href)="([^"]+)"', html) == ["https://doi.org/10.1136/bmj.k1614"]
    assert "<script" not in html and "url(" not in html


def test_the_report_shows_the_numbers_of_the_result_files():
    text = words(build(NUMBERS, METHOD))
    main = NUMBERS["main"]
    for value in (f"{main['ratio']:.3f}", f"{main['low']:.3f} to {main['high']:.3f}", f"{main['visits']:,}", "&lt;0.0001", "Under 5 of 7,925", "92.2% to 93.0%", "S4 Without suspected duplicates (none to leave out)"):
        assert value in text


def test_a_hidden_count_stays_hidden():
    results = copy.deepcopy(NUMBERS)
    results["characteristics"][2] |= {"control": None}
    assert "other hidden 0" in words(build(results, METHOD))


@pytest.mark.parametrize(("low", "high", "says"), [(0.4, 0.5, "sooner"), (0.9, 1.1, "does not show"), (1.1, 1.3, "later")])
def test_the_headline_follows_the_interval(low, high, says):
    assert says in headline({"ratio": (low + high) / 2, "low": low, "high": high})


def test_the_sentence_about_a_set_of_ratios_follows_the_intervals():
    def row(low, high):
        return {"ratio": 1.0, "low": low, "high": high}

    assert "every interval is under 1" in spread([row(0.4, 0.5), row(None, None)])
    assert "every interval is over 1" in spread([row(1.1, 1.5)])
    assert "1 of 2 intervals hold 1" in spread([row(0.4, 0.5), row(0.9, 1.1)])
    assert "Some intervals" in spread([row(0.4, 0.5), row(1.1, 1.2)])


def test_a_clear_other_outcome_is_named():
    assert others([{"title": "Completeness", "p": 0.01}, {"title": "Left", "p": None}]) == "A clear difference in: completeness."


def test_every_change_of_the_plan_is_in_the_report():
    plan = (RESULTS.parent.parent / "docs/research/analysis-plan.md").read_text(encoding="utf-8")
    changes = re.findall(r"^\| (1\.\d+) \|", plan, flags=re.M)[1:]
    # The last version only adds rules for paper forms: a freeze without them stays with the version before.
    assert changes[-2:] == [NUMBERS["plan"], PAPER_PLAN_VERSION]
    html = build(NUMBERS, METHOD)
    assert re.findall(r"<li><b>(1\.\d+)</b>", html) == changes[:-1]
    assert re.findall(r"<li><b>(1\.\d+)</b>", build(NUMBERS | {"plan": PAPER_PLAN_VERSION}, METHOD)) == changes
    assert "after the first results were seen" in html


@pytest.mark.parametrize(("low", "high", "says"), [(0.4, 0.5, "holds the true"), (0.3, 0.4, "does not hold the true")])
def test_the_result_is_compared_with_the_planted_answer(low, high, says):
    assert says in recovery({"ratio": 0.4, "low": low, "high": high}, 0.458)


def test_no_effect_is_claimed_when_the_interval_holds_1():
    assert "does not find it clearly" in meaning({"low": 0.9, "high": 1.1})
    assert "finds an effect" in meaning({"low": 0.4, "high": 0.5})


def test_the_power_sentence_gives_the_spread_that_it_depends_on():
    assert "about 0.90 when the months of a hospital differ by 0.07 on the log scale and about 0.82 when" in words(build(NUMBERS, METHOD))


def test_the_sentence_about_the_periods_follows_the_cells():
    def cell(period, mode, minutes):
        return {"site": "S01", "period": period, "mode": mode, "medianMinutes": minutes, "visits": 9}

    assert "each TriageHub period is faster" in wedge([cell(0, "control", 20), cell(1, "triagehub", 9)])[1]
    assert "1 of 2" in wedge([cell(0, "control", 20), cell(1, "triagehub", 9), cell(2, "triagehub", 21)])[1]
    assert "No hospital has both" in wedge([cell(0, "control", 20)])[1]


def test_a_group_with_no_estimate_does_not_stop_the_report():
    results = copy.deepcopy(NUMBERS)
    results["subgroups"][0] |= {"ratio": None, "low": None, "high": None, "p": None, "level": "<none>"}
    results["quality"]["faults"][0]["control"] = {"faults": 0, "base": 0}
    html = build(results, METHOD)
    assert "&lt;none&gt; " in words(html) and "<none>" not in html
    assert "No ratio could be calculated" in build(results | {"subgroups": []}, METHOD)
