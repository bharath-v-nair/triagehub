"""python -m study <freeze folder> <output folder>"""

import argparse
import json
import sys
from pathlib import Path

from study import freeze, report
from study.results import build


def main() -> int:
    parser = argparse.ArgumentParser(prog="study", description="Turns a data freeze into the study results (docs/research/analysis-plan.md).")
    parser.add_argument("freeze", type=Path)
    parser.add_argument("out", type=Path)
    args = parser.parse_args()
    # The score of the method is measured apart (study/method.py), so the report reads the file that is there.
    if not (args.out / "method.json").is_file():
        print(f"Stopped: {args.out} holds no method.json. Copy it from analysis/results, or make it with study.method.", file=sys.stderr)
        return 1
    try:
        results = build(freeze.read(args.freeze))
    except freeze.FreezeError as error:
        print(f"Stopped: {error}", file=sys.stderr)
        return 1
    (args.out / "results.json").write_text(json.dumps(results, indent=1, ensure_ascii=False) + "\n", encoding="utf-8", newline="\n")
    method = json.loads((args.out / "method.json").read_text(encoding="utf-8"))
    (args.out / "report.html").write_text(report.build(results, method), encoding="utf-8", newline="\n")
    main = results["main"]
    print(f"Door-to-triage, TriageHub / control: {main['ratio']} (95% interval {main['low']} to {main['high']}), {main['visits']} visits")
    return 0


if __name__ == "__main__":
    sys.exit(main())
