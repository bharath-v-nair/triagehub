import hashlib
import json

import pytest

from study import freeze


def write(folder, visits="research_id\r\na\r\nb\r\n", rows=2, listed=None):
    files = {"visits.csv": visits, "data-queries.csv": "query_id,status\r\n"}
    for name, text in files.items():
        (folder / name).write_bytes(text.encode())
    entries = [{"name": n, "rows": rows if n == "visits.csv" else 0, "bytes": len(t), "sha256": hashlib.sha256(t.encode()).hexdigest()}
               for n, t in files.items() if listed is None or n in listed]
    (folder / "manifest.json").write_text(json.dumps({"freeze": 3, "label": "x", "lastDay": "2026-07-01", "createdAt": "2026-07-02", "files": entries}))
    return folder


def test_a_freeze_with_matching_hashes_is_read(tmp_path):
    found = freeze.read(write(tmp_path))
    assert (found.info["number"], len(found.visits), len(found.queries)) == (3, 2, 0)


def test_one_changed_byte_stops_the_analysis(tmp_path):
    write(tmp_path)
    (tmp_path / "visits.csv").write_bytes(b"research_id\r\na\r\nc\r\n")
    with pytest.raises(freeze.FreezeError, match="visits.csv does not match"):
        freeze.read(tmp_path)


def test_a_missing_file_a_wrong_row_count_or_an_unlisted_file_stops_the_analysis(tmp_path):
    (write(tmp_path) / "data-queries.csv").unlink()
    with pytest.raises(freeze.FreezeError, match="missing"):
        freeze.read(tmp_path)
    with pytest.raises(freeze.FreezeError, match="2 rows"):
        freeze.read(write(tmp_path, rows=9))
    with pytest.raises(freeze.FreezeError, match="does not list visits.csv"):
        freeze.read(write(tmp_path, listed=["data-queries.csv"]))
