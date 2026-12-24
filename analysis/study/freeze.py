"""Reads a data freeze (ADR 0033), and only one whose files still match their SHA-256."""

import gzip
import hashlib
import io
import json
from dataclasses import dataclass
from pathlib import Path

import pandas as pd


class FreezeError(Exception):
    """The freeze must not be analysed."""


@dataclass(frozen=True)
class Freeze:
    info: dict
    visits: pd.DataFrame
    queries: pd.DataFrame


def _content(folder: Path, name: str) -> bytes:
    """A file as the application gave it out. A large one may be stored compressed: the hash is of the plain file."""
    if (folder / name).exists():
        return (folder / name).read_bytes()
    if (folder / f"{name}.gz").exists():
        return gzip.decompress((folder / f"{name}.gz").read_bytes())
    raise FreezeError(f"{name} is missing")


def read(folder: Path) -> Freeze:
    manifest = json.loads(_content(folder, "manifest.json"))
    files = {}
    for entry in manifest["files"]:
        content = _content(folder, entry["name"])
        if hashlib.sha256(content).hexdigest() != entry["sha256"]:
            raise FreezeError(f"{entry['name']} does not match its SHA-256 in manifest.json")
        files[entry["name"]] = (content, entry)
    for name in ("visits.csv", "data-queries.csv"):
        if name not in files:
            raise FreezeError(f"manifest.json does not list {name}")
    content, entry = files["visits.csv"]
    visits = pd.read_csv(io.BytesIO(content))
    if len(visits) != entry["rows"]:
        raise FreezeError(f"visits.csv has {len(visits)} rows, manifest.json says {entry['rows']}")
    info = {
        "number": manifest["freeze"],
        "label": manifest["label"],
        "lastDay": manifest["lastDay"],
        "createdAt": manifest["createdAt"],
        "visits": len(visits),
        "visitsSha256": entry["sha256"],
    }
    return Freeze(info, visits, pd.read_csv(io.BytesIO(files["data-queries.csv"][0])))
