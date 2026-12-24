import copy
import json
import re
from pathlib import Path

import pytest

from study.report import BANNER, build, headline, others, spread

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
