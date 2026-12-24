"""The study report as one HTML page that prints as A4, made only from results.json and method.json."""

import math
from html import escape

from study import PAPER_PLAN_VERSION

BANNER = "Demonstration on demo data"
PAPER_CHANGE = (
    "\n<li><b>1.5</b> adds rules for keyed-in paper forms. The form has no place for the reason of a lowered zone, so a missing reason is not known on paper. "
    "Paper forms are left out of that comparison, and of the counts of late entries and of times of the next triage. A form without an outcome is left out of the patients who left without being seen, and one without an arrival time out of check S6. No main analysis changed.</li>"
)
TICKS = (0.4, 0.5, 0.7, 1.0)
GROUP = {"control": "Paper", "triagehub": "TriageHub"}
ENDINGS = {
    "absconded": "Left without telling staff", "admitted_icu": "Admitted to ICU", "admitted_ward": "Admitted to a ward", "died_in_ed": "Died in the ED",
    "discharged": "Discharged", "lama_dama": "Left against medical advice", "referred_higher_centre": "Referred to a higher centre", "sent_to_op_fast_track": "Sent to the OP fast track",
}


def n(count: int | None) -> str:
    """A hidden count can be more than 4: the next smallest is hidden with it."""
    return "hidden" if count is None else f"{count:,}"


def p_value(p: float | None) -> str:
    return "none" if p is None else "&lt;0.0001" if p < 0.0001 else f"{p:.4f}"


def interval(row: dict) -> str:
    return "" if row["low"] is None else f"{row['low']:.3f} to {row['high']:.3f}"


def ratio_cells(row: dict) -> list[str]:
    """A small group can have no estimate."""
    return ["none" if row["ratio"] is None else f"{row['ratio']:.3f}", f"<span class=nb>{interval(row) or 'none'}</span>", p_value(row["p"])]


def signed(value: float) -> str:
    return f"{'+' if value > 0 else '−' if value < 0 else ''}{abs(value):.1f}"


def table(head: list[str], rows: list[list[str]], caption: str, numbers_from: int = 1, classes: list[str] | None = None) -> str:
    """The first columns hold words and the others numbers. Cells are HTML: a caller escapes what it did not write."""
    def cell(tag: str, i: int, value: str) -> str:
        return f"<{tag}{' class=n' if i >= numbers_from else ''}{' scope=col' if tag == 'th' else ''}>{value}</{tag}>"

    body = "".join(f"<tr{f' class={c}' if c else ''}>" + "".join(cell("td", i, v) for i, v in enumerate(row)) + "</tr>"
                   for row, c in zip(rows, classes or [""] * len(rows)))
    return f"<table><caption>{caption}</caption><thead><tr>{''.join(cell('th', i, h) for i, h in enumerate(head))}</tr></thead><tbody>{body}</tbody></table>"


def forest(rows: list[tuple[str, dict]], label: str) -> str:
    """Ratios with their intervals on one logarithmic axis. The table beside it holds the same numbers."""
    names, width, line = 300, 680, 24
    rows = [(title, row) for title, row in rows if row["ratio"] is not None]
    low = min([0.35] + [r["low"] or r["ratio"] for _, r in rows]) * 0.97
    high = max([1.1] + [r["high"] or r["ratio"] for _, r in rows]) * 1.03
    bottom = line * len(rows) + 6

    def x(ratio: float) -> str:
        return f"{names + (width - names) * (math.log(ratio) - math.log(low)) / (math.log(high) - math.log(low)):.1f}"

    parts = [f'<svg viewBox="0 0 {width} {bottom + 22}" role="img" aria-label="{escape(label)}">',
             f'<line class="one" x1="{x(1)}" x2="{x(1)}" y1="0" y2="{bottom}"/>']
    parts += [f'<text class="tick" x="{x(t)}" y="{bottom + 16}">{t:g}</text>' for t in TICKS]
    for i, (title, row) in enumerate(rows):
        y = line * i + 15
        parts.append(f'<text x="0" y="{y + 4}">{escape(title)}</text>')
        if row["low"] is not None:
            parts.append(f'<line class="reach" x1="{x(row["low"])}" x2="{x(row["high"])}" y1="{y}" y2="{y}"/>')
        parts.append(f'<circle cx="{x(row["ratio"])}" cy="{y}" r="{6 if i == 0 and title == "Main result" else 4}"/>')
    return "".join(parts) + "</svg>"


def histogram(score: dict) -> str:
    """The estimates of the generated trials, in steps of 0.01, and the true ratio."""
    steps: dict[int, int] = {}
    for estimate in score["estimates"]:
        steps[math.floor(estimate * 100 + 1e-9)] = steps.get(math.floor(estimate * 100 + 1e-9), 0) + 1
    first, last, top = min(steps) - 1, max(steps) + 2, max(steps.values())
    size, height = 680 / (last - first), 130
    bars = "".join(f'<rect x="{(s - first) * size + 1:.1f}" y="{height - 110 * c / top:.1f}" width="{size - 2:.1f}" height="{110 * c / top:.1f}"/>' for s, c in sorted(steps.items()))
    marks = "".join(f'<text class="tick" x="{(s - first) * size:.1f}" y="{height + 16}">{s / 100:.2f}</text>' for s in range(first + 1, last) if s % 2 == 0)
    true = (score["plantedRatio"] * 100 - first) * size
    return (f'<svg viewBox="0 0 680 {height + 22}" role="img" aria-label="Ratios found in {score["trials"]} generated trials, around the true ratio">'
            f'{bars}<line class="true" x1="{true:.1f}" x2="{true:.1f}" y1="0" y2="{height}"/>{marks}</svg>')


def headline(main: dict) -> str:
    def shorter(ratio: float) -> str:
        return f"{100 * (1 - ratio):.1f}%"

    if main["low"] is None:
        return "The data is too small for an answer."
    if main["high"] < 1:
        return f"Triage came {shorter(main['ratio'])} sooner with TriageHub (95% interval {shorter(main['high'])} to {shorter(main['low'])})."
    if main["low"] > 1:
        return f"Triage came later with TriageHub: {main['ratio']:.3f} times as long (95% interval {interval(main)})."
    return f"The data does not show a clear difference in the time to triage (ratio {main['ratio']:.3f}, 95% interval {interval(main)})."


def spread(rows: list[dict]) -> str:
    ratios, intervals = [r["ratio"] for r in rows if r["ratio"] is not None], [(r["low"], r["high"]) for r in rows if r["low"] is not None]
    if not ratios:
        return "No ratio could be calculated."
    text = f"Every ratio is between {min(ratios):.3f} and {max(ratios):.3f}"
    if not intervals:
        return f"{text}. None has an interval."
    if holding := sum(low <= 1 <= high for low, high in intervals):
        return f"{text}. {holding} of {len(intervals)} intervals hold 1, which means no clear difference."
    if all(high < 1 for _, high in intervals):
        return f"{text}, and every interval is under 1."
    if all(low > 1 for low, _ in intervals):
        return f"{text}, and every interval is over 1."
    return f"{text}. Some intervals are under 1 and some are over 1."


def check_title(row: dict, main: dict) -> str:
    """S3 to S5 leave visits out. When there were none, the check repeats the main result and proves nothing."""
    nothing = row["code"] in ("S3", "S4", "S5") and row["visits"] == main["visits"]
    return f"{row['code']} {row['title']}" + (" (none to leave out)" if nothing else "")


def others(secondary: list[dict]) -> str:
    compared = [s for s in secondary if s.get("p") is not None]
    clear = [escape(s["title"].lower()) for s in compared if s["p"] < 0.05]
    if not compared:
        return "None of the other outcomes could be compared."
    return f"A clear difference in: {', '.join(clear)}." if clear else f"No clear difference in the {len(compared)} other outcomes that could be compared."


def recovery(main: dict, planted: float) -> str:
    """Analysis plan §10: the result of the freeze beside the answer that was put into it."""
    if main["low"] is None:
        return ""
    holds = "holds" if main["low"] <= planted <= main["high"] else "does not hold"
    return f"The ratio put into the demo data is {planted:.3f}. The main result is {main['ratio']:.3f}, and its interval, {interval(main)}, {holds} the true ratio."


def meaning(main: dict) -> str:
    found = main["low"] is not None and not main["low"] <= 1 <= main["high"]
    return ("The analysis finds an effect that was put into the data." if found else "An effect was put into the data, and the analysis does not find it clearly.") + " It does not show that TriageHub helps patients."


def smallest_effects(power: dict) -> str:
    """The first sample share of the file is the one of the freeze. The answer depends on how much a hospital differs from month to month."""
    rows = sorted((r for r in power["rows"] if r["share"] == power["rows"][0]["share"]), key=lambda r: r["cellSd"])
    return " and ".join(f"about {r['smallest']:.2f} when the months of a hospital differ by {r['cellSd']:.2f} on the log scale" for r in rows)


def wedge(cells: list[dict]) -> tuple[str, str]:
    """The table of hospitals and periods, and what it shows in one sentence."""
    sites, periods = sorted({c["site"] for c in cells}), sorted({c["period"] for c in cells})
    at = {(c["site"], c["period"]): c for c in cells}
    body = ""
    faster = []
    for site in sites:
        row = [at.get((site, p)) for p in periods]
        paper = [c["medianMinutes"] for c in row if c and c["mode"] == "control"]
        faster += [c["medianMinutes"] < min(paper) for c in row if c and c["mode"] == "triagehub" and paper]
        body += f"<tr><td>{escape(site)}</td>" + "".join(f'<td class="{c["mode"]}"><b>{c["medianMinutes"]:.1f}</b> {n(c["visits"])}</td>' if c else "<td></td>" for c in row) + "</tr>"
    head = "".join(f"<th scope=col>Period {p + 1}</th>" for p in periods)
    text = ("In every hospital, each TriageHub period is faster than each paper period." if faster and all(faster)
            else "No hospital has both kinds of period." if not faster
            else f"{sum(faster)} of {len(faster)} TriageHub periods are faster than every paper period of the same hospital.")
    caption = '<p class="cap" id="wedge">Median minutes from arrival to first triage, then the number of visits. <span class="key control">Paper</span> <span class="key triagehub">TriageHub</span></p>'
    return f'{caption}<table class="wedge" aria-labelledby="wedge"><thead><tr><th scope=col>Hospital</th>{head}</tr></thead><tbody>{body}</tbody></table>', text


def outcome(row: dict) -> list[str]:
    if "notAvailable" in row:
        return [escape(row["title"]), "", "", f"Not available. {escape(row['notAvailable'])}"]

    def share(group: dict) -> str:
        return f"Under 5 of {n(group['base'])}" if group["events"] is None else f"{group['percent']:.1f}% ({n(group['events'])} of {n(group['base'])})"

    difference = ("Too few to compare" + (". All may be second registrations" if row["allSuspectedDuplicates"] else "") if row["difference"] is None
                  else f"{signed(row['difference'])} points ({signed(row['low'])} to {signed(row['high'])})")
    return [escape(row["title"]), share(row["control"]), share(row["triagehub"]), difference]


def build(results: dict, method: dict) -> str:
    main, freeze, flow = results["main"], results["freeze"], {f["code"]: f for f in results["flow"]}
    checks = [("Main result", main)] + [(check_title(s, main), s) for s in results["sensitivity"]]
    groups = [(f"{g['group']}: {g['level']}", g) for g in results["subgroups"]]
    s1 = next(s for s in results["sensitivity"] if s["code"] == "S1")
    grid, grid_text = wedge(results["cells"])
    effect, fresh, none = method["effect"], method["fresh"], method["noEffect"]
    other = others(results["secondary"])
    carried = [h["coverage"]["percent"] for h in method["harder"] if h["carry"] > 0]
    biased = abs(fresh["bias"]) > 2 * fresh["biasError"]
    died = next((e for e in results["endings"] if e["level"] == "died_in_ed"), {"control": 0, "triagehub": 0})
    kept = {"freeze", "study", "main"}
    quality = results["quality"]
    triaged = next(s for s in results["secondary"] if s["code"] == "complete")

    flow_table = table(["Step", "Paper", "TriageHub", "All"], [[escape(f["title"]), n(f["control"]), n(f["triagehub"]), n(f["total"])] for f in results["flow"]],
                       "Visits at each step", classes=["" if f["code"] in kept else "out" for f in results["flow"]])
    ratio_head = ["Ratio", "95% interval", "p"]
    check_table = table(["Analysis", "Visits", *ratio_head], [[escape(t), n(r["visits"]), *ratio_cells(r)] for t, r in checks], "The main result and its checks")
    group_table = table(["Group", "Paper", "TriageHub", *ratio_head], [[escape(t), n(r["control"]), n(r["triagehub"]), *ratio_cells(r)] for t, r in groups], "Visits and ratio in each group")
    other_table = table(["Outcome", "Paper", "TriageHub", "Difference (95% interval)"], [outcome(s) for s in results["secondary"]], "Other outcomes")
    people = [(c["group"], c["level"], c) for c in results["characteristics"]] + [("How the visit ended", ENDINGS.get(e["level"], e["level"]), e) for e in results["endings"]]
    people_table = table(["", "Patients", "Paper", "TriageHub"], [[escape(g) if i == 0 or people[i - 1][0] != g else "", escape(level), n(c["control"]), n(c["triagehub"])] for i, (g, level, c) in enumerate(people)],
                         "Patients in each group. “Hidden” stands for 1 to 4 people, or for the next smallest count when the total would give those away. How the visit ended: patients with a triage only", numbers_from=2).replace("<table>", '<table class="long">', 1)
    fault_table = table(["Fault", "Paper", "TriageHub"], [[escape(f["title"]), *(f"{100 * f[g]['faults'] / f[g]['base']:.1f}% ({n(f[g]['faults'])})" if f[g]["base"] else "not known" for g in GROUP)] for f in quality["faults"]], "Share of visits with each fault")
    method_table = table(["Generated trials", "True ratio", "Found, main model", "Found, check S1", "Intervals that hold it", "Significant"],
                         [[f"{t}, {s['trials']} trials", f"{s['plantedRatio']:.3f}", f"{s['meanRatio']:.3f}", f"{s['s1']['meanRatio']:.3f}", f"{s['coverage']['percent']:.1f}%", f"{s['significant']['percent']:.1f}%"]
                          for t, s in (("With the effect", effect), ("With the effect, second set", fresh), ("With no effect", none))], "The method on trials with a known answer")
    open_queries = "" if not quality["queries"] else f"Still open: {quality['openQueries']}." if quality["openQueries"] else "All of them are closed."

    return f"""<!DOCTYPE html>
<html lang="en">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>Study report: {BANNER.lower()}</title>
<style>{STYLE}</style>
</head>
<body>
<header class="cover">
<p class="banner">{BANNER}</p>
<h1>Digital triage in seven emergency departments: time from arrival to first triage</h1>
<p class="lead">Report of a stepped-wedge study, made by the analysis program from one locked data freeze.</p>
<p><b>Nobody ran this study.</b> A program generated every visit, and the effect in the data was planted to test the analysis. No hospital, funder or public body took part, and none of them found these results. The hospitals are codes, S01 to S07.</p>
<dl>
<div><dt>Data freeze</dt><dd>{escape(freeze['label'])}</dd></div>
<div><dt>Last day of arrivals</dt><dd>{escape(freeze['lastDay'])}</dd></div>
<div><dt>Visits</dt><dd>{n(freeze['visits'])}</dd></div>
<div><dt>Analysis plan</dt><dd>Version {escape(results['plan'])}</dd></div>
<div><dt>SHA-256 of the visits</dt><dd class="hash">{escape(freeze['visitsSha256'])}</dd></div>
</dl>
</header>

<section class="summary">
<h2>Summary</h2>
<p class="answer">{headline(main)}</p>
<dl>
<div><dt>Question</dt><dd>Does triage with TriageHub, compared with paper triage, shorten the time from arrival to first triage?</dd></div>
<div><dt>Design</dt><dd>Seven hospitals start on paper. One more moves to TriageHub in each period of 30 days, until all use it.</dd></div>
<div><dt>Main result</dt><dd>Typical time {main['controlMinutes']:.1f} minutes on paper and {main['triagehubMinutes']:.1f} minutes with TriageHub. Ratio {main['ratio']:.3f}, 95% interval {interval(main)}, {n(main['visits'])} visits.</dd></div>
<div><dt>Checks</dt><dd>{spread([r for _, r in checks])}</dd></div>
<div><dt>Other outcomes</dt><dd>{other}</dd></div>
<div><dt>What it means</dt><dd>{meaning(main)}</dd></div>
</dl>
</section>

<section>
<h2>1. Methods</h2>
<h3>Design</h3>
<p>All seven hospitals are on paper in period 1 and all use TriageHub in period 8. The planned schedule decides the group of a visit, whatever the hospital used that day. Staff and patients know the group. The order of the hospitals was not drawn at random, which a real study must do.</p>
<h3>Outcomes</h3>
<p>The main outcome is the time from arrival to first triage. The other outcomes are complete vital signs, patients who left without being seen, zones lowered without a reason, and re-triage on time.</p>
<h3>Analysis</h3>
<p>The main analysis is a linear mixed model on the logarithm of the minutes. It takes account of calendar time, of the differences between hospitals, and of the change in one hospital from period to period. Its result is a ratio: 1 means no difference, and under 1 means that triage came sooner with TriageHub. Only the main outcome is tested to decide. The main analysis does not fill in missing values.</p>
<h3>Changes to the plan</h3>
<p>Version 1.0 was written before the results were read. Every change below was made after the first results were seen. None of them changed the main model.</p>
<ul>
<li><b>1.1</b> says which tables hide small counts. No analysis changed.</li>
<li><b>1.2</b> states the degrees of freedom of check S7, and one hidden count now also hides a second one. The program fits the same main model in a safer way, because the general routine could stop at a wrong answer in small groups.</li>
<li><b>1.3</b> adds a second set of 400 generated trials and the score of check S1, to explain a small error seen in the first set. The simulations of carry-over and power are analysed as check S1. No analysis of the data freeze changed.</li>
<li><b>1.4</b> adds the analysis of re-triage on time, after the first results were seen. The outcome was named from the start, but the data freeze did not hold the due times. Its exact definition was written with this version. A new freeze of the same generated visits, with their re-triages added, holds the due times. The size of this effect in the demo data was already public.</li>{PAPER_CHANGE if results["plan"] == PAPER_PLAN_VERSION else ""}
</ul>
</section>

<section>
<h2>2. Results</h2>
<h3>Which visits count</h3>
<p>{n(main['visits'])} of {n(freeze['visits'])} visits are in the main result. {n(flow['study']['total'])} are in the study set, the base for patients who left without being seen. Re-triage on time uses the re-triages that came due. The other outcomes use the visits with a triage.</p>
{flow_table}
<h3>Main result</h3>
<p>{headline(main)} {spread([r for _, r in checks])}</p>
<p>Spread of the times on the log scale: {main['siteSd']:.3f} between hospitals, {main['cellSd']:.3f} between the periods of one hospital, {main['residualSd']:.3f} between patients.</p>
<figure>{forest(checks, "Ratio and 95% interval of the main result and of each check")}<figcaption>Ratio of the times with its 95% interval. The line at 1 means no difference. S2 gives no interval, and it assumes a random order of the hospitals, which this data does not have.</figcaption></figure>
{check_table}
<h3>By hospital and period</h3>
<p>{grid_text}</p>
{grid}
<h3>Other outcomes</h3>
<p>{other} Their intervals are not corrected for the number of outcomes.</p>
{other_table}
<h3>Groups of patients</h3>
<p>{spread([r for _, r in groups])} These groups are for ideas only. The zone is set after the switch, so the zone groups can be biased.</p>
<figure>{forest(groups, "Ratio and 95% interval in each group of patients")}<figcaption>Ratio of the times with its 95% interval in each group.</figcaption></figure>
{group_table}
<h3>The patients</h3>
{people_table}
</section>

<section>
<h2>3. Safety</h2>
<p>The plan has no safety outcome to test, and the data freeze holds no reports of harm. This section gives counts only.</p>
<ul>
<li>Deaths in the emergency department after triage: {n(died['control'])} on paper and {n(died['triagehub'])} with TriageHub, of {n(triaged['control']['base'])} and {n(triaged['triagehub']['base'])} visits with a triage. The two groups differ in size and in calendar time, so the counts cannot be compared directly.</li>
<li>Zones lowered without a reason, and patients who left without being seen, are in the table of other outcomes.</li>
</ul>
<p>A real study needs a plan for safety reports, and people outside the study team who read them while it runs.</p>
</section>

<section>
<h2>4. Data quality</h2>
<p>{n(quality['queries'])} data queries about doubtful values were raised. {open_queries}</p>
{fault_table}
</section>

<section>
<h2>5. Can the method be trusted?</h2>
<p>The same analysis ran on whole generated trials with a known answer. About 95% of its intervals should hold that answer, and about 5% of the trials with no effect should look significant.</p>
{method_table}
<p>The second set was not in the first plan. It was added after the small error in the first set was seen.</p>
<figure>{histogram(effect)}<figcaption>The ratio that the main model found in each of the {effect['trials']} trials with the effect. The line is the true ratio, {effect['plantedRatio']:.3f}.</figcaption></figure>
<p>{recovery(main, effect['plantedRatio'])}</p>
<p>The main model found a mean ratio of {fresh['meanRatio']:.3f} in the second set, where the truth is {fresh['plantedRatio']:.3f}. {"This small error is more than chance. It comes from the fixed order of the hospitals. " if biased else ""}Check S1 takes out the fixed differences between hospitals and found {fresh['s1']['meanRatio']:.3f}. On the data of this report, S1 gives {s1['ratio']:.3f} ({interval(s1)}).</p>
<p>The last two answers come from {method['power']['simulations']:,} quick simulations for each case, analysed as check S1. When a good or bad month of a hospital carries over to the next one, only {min(carried):.1f}% to {max(carried):.1f}% of the intervals hold the answer, not 95%.</p>
<p>The smallest effect that the study finds with 80% power is a ratio of {smallest_effects(method['power'])}. In the demo data the months differ by {main['cellSd']:.2f}.</p>
</section>

<section>
<h2>6. Limits</h2>
<ul>
<li><b>The data is generated</b> with nearly the shape that the model assumes. A real hospital can be different.</li>
<li><b>The order of the hospitals is fixed.</b> A real study must draw it at random.</li>
<li><b>Seven hospitals are few.</b> One unusual hospital weighs a lot.</li>
<li><b>The data keeps a small sample of the visits,</b> so rare events cannot be compared.</li>
<li><b>The effect in the data is the same everywhere</b> and does not grow or fade. A real one might.</li>
</ul>
</section>

<section>
<h2>7. Next steps for a real study</h2>
<ol>
<li>Get ethics approval and register the study before the first patient.</li>
<li>Draw the order of the hospitals at random, and record how.</li>
<li>Name the safety outcomes, and who reads them.</li>
<li>Calculate the power again with the hospitals' own numbers.</li>
</ol>
</section>

<section>
<h2>8. Make this report again</h2>
<p>The same freeze gives the same report. The program stops if a file of the freeze does not match its SHA-256. The commands are in <code>analysis/README.md</code>, the plan in <code>docs/research/analysis-plan.md</code>, and the check of the method in <code>docs/research/method-check.md</code>.</p>
<p>The CONSORT extension for stepped-wedge trials was the guide for this report: Hemming K, et al. <i>BMJ</i> 2018;363:k1614. <a href="https://doi.org/10.1136/bmj.k1614">doi.org/10.1136/bmj.k1614</a></p>
</section>
<footer>{BANNER}</footer>
</body>
</html>
"""


# On paper the footer is a margin box of every page, with the page number; on a screen it is a line that stays at the bottom.
STYLE = """
:root{color-scheme:light dark;--ink:#1c1f23;--soft:#565a61;--page:#fff;--line:#d8d3ca;--paper:#dedad2;--app:#155e75;--app-ink:#fff;--tint:#e3eef2}
@media screen and (prefers-color-scheme:dark){:root{--ink:#e8e6e1;--soft:#aba79f;--page:#1b1c1f;--line:#3d3e43;--paper:#3a3b40;--app:#7fb8d6;--app-ink:#0b1b33;--tint:#14293a}}
*{box-sizing:border-box}
body{margin:0 auto;padding:32px 24px 64px;max-width:820px;background:var(--page);color:var(--ink);font:16px/1.55 "IBM Plex Sans",system-ui,sans-serif}
h1{font-size:2.1rem;line-height:1.15;letter-spacing:-.015em;margin:0 0 16px;text-wrap:balance}
h2{font-size:1.45rem;line-height:1.25;margin:48px 0 8px;padding-top:12px;border-top:3px solid var(--app)}
h3{font-size:1.08rem;margin:28px 0 4px}
p,ul,ol{margin:8px 0;max-width:72ch}li{margin:6px 0}
a{color:inherit}
.banner{display:inline-block;margin:0 0 40px;padding:8px 14px;border:2px solid currentColor;color:var(--app);font-weight:700;font-size:1.15rem}
.lead{font-size:1.15rem;color:var(--soft)}
dl{margin:20px 0;border-top:1px solid var(--line)}
dl div{display:grid;grid-template-columns:11rem minmax(0,1fr);gap:16px;padding:8px 0;border-bottom:1px solid var(--line)}
dt{color:var(--soft)}dd{margin:0}.hash{overflow-wrap:anywhere;font-family:"IBM Plex Mono",ui-monospace,monospace;font-size:.85rem}
.answer{font-size:1.45rem;line-height:1.3;font-weight:650;text-wrap:balance}
table{width:100%;border-collapse:collapse;margin:14px 0 20px;font-size:.88rem;font-variant-numeric:tabular-nums}
caption{text-align:left;color:var(--soft);padding-bottom:6px}.cap{color:var(--soft);font-size:.88rem;margin:14px 0 0}.nb{white-space:nowrap}
th,td{padding:5px 8px 5px 0;text-align:left;vertical-align:top;border-bottom:1px solid var(--line)}
th{font-weight:600;vertical-align:bottom}.n{text-align:right;padding:5px 0 5px 12px}
.out td{color:var(--soft)}.out td:first-child{padding-left:18px}
.wedge{border-collapse:separate;border-spacing:2px}.wedge td,.wedge th{border:0;padding:5px 6px}.wedge b{display:block}
.control{background:var(--paper)}.triagehub{background:var(--app);color:var(--app-ink)}.key{padding:1px 8px;margin-left:6px}
figure{margin:16px 0}figcaption{color:var(--soft);font-size:.88rem}
svg{display:block;width:100%;height:auto;font-size:13px;fill:var(--ink)}
svg .one{stroke:var(--soft)}svg .true{stroke:var(--ink);stroke-width:3}svg .reach{stroke:var(--app);stroke-width:2}svg circle,svg rect{fill:var(--app)}svg .tick{text-anchor:middle;fill:var(--soft)}
footer{position:fixed;inset:auto 0 0;padding:6px;text-align:center;font-size:.88rem;font-weight:600;background:var(--tint)}
@media (max-width:640px){body{padding:20px 16px 56px}h1{font-size:1.6rem}dl div{grid-template-columns:1fr;gap:0}
table{display:block}td:first-child{min-width:8.5rem}.wedge td:first-child{min-width:0}
table,figure{overflow-x:auto;background:linear-gradient(90deg,var(--page) 40%,transparent) 0 0/40px 100% local,linear-gradient(270deg,var(--page) 40%,transparent) 100% 0/40px 100% local,linear-gradient(90deg,var(--line),transparent) 0 0/14px 100% scroll,linear-gradient(270deg,var(--line),transparent) 100% 0/14px 100% scroll;background-repeat:no-repeat}
figure svg{min-width:600px}figcaption{position:sticky;left:0}}
@page{size:A4;margin:18mm 18mm 20mm;@bottom-left{content:"Demonstration on demo data";font:600 9pt sans-serif}@bottom-right{content:counter(page) " / " counter(pages);font:9pt sans-serif}}
@media print{body{max-width:none;padding:0;font-size:10.5pt;print-color-adjust:exact;-webkit-print-color-adjust:exact}footer{display:none}
.cover{min-height:235mm;padding-top:40mm}.summary h2{margin-top:0}.cover,.summary{break-after:page}
h2,h3,caption,.cap{break-after:avoid}h3+p{break-inside:avoid;break-after:avoid}figure,tr,li,table,section:last-of-type{break-inside:avoid}p,li{orphans:3;widows:3}
/* The long table may go over two pages, but only between two groups: a row whose next row has no group name stays with it. */
.long{break-inside:auto}.long tr:has(+tr td:first-child:empty){break-after:avoid}h2{margin-top:24px}h3{margin-top:16px}thead{display:table-header-group}}
"""
