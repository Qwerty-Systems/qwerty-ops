"""Import/export in the Job Application Hub's format, plus CSV and calendar (.ics) export.

Hub format on disk: <dir>/<collection>/<doc_id>.json, one JSON document per file,
exactly what `ArtifactData list ... out_dir=<dir>` writes. A single-file bundle
{"applications": {id: doc}, "answers": {...}, ...} is accepted too.
"""

from __future__ import annotations

import csv
import json
from datetime import datetime, timezone
from pathlib import Path

from .models import parse_date
from .store import COLLECTIONS, Store

CSV_FIELDS = ["id", "role", "company", "status", "approval", "fitScore", "location", "salary", "deadline",
              "dateApplied", "followUp", "source", "link", "contact", "notes"]


def _newer(incoming: dict, existing: dict | None) -> bool:
    if existing is None:
        return True
    return str(incoming.get("updatedAt") or "") >= str(existing.get("updatedAt") or "")


def import_records(store: Store, records: dict[str, dict[str, dict]], mode: str = "newer") -> dict:
    """mode: 'newer' keeps whichever copy has the later updatedAt; 'overwrite' always takes incoming; 'missing' only adds."""
    counts = {}
    for collection, docs in records.items():
        if collection not in COLLECTIONS:
            continue
        added = updated = skipped = 0
        for doc_id, doc in docs.items():
            existing = store.get(collection, doc_id)
            if existing and (mode == "missing" or (mode == "newer" and not _newer(doc, existing))):
                skipped += 1
                continue
            store.put(collection, doc_id, doc, actor="import", action="import")
            if existing:
                updated += 1
            else:
                added += 1
        counts[collection] = {"added": added, "updated": updated, "skipped": skipped}
    return counts


def read_hub(path: str | Path) -> dict[str, dict[str, dict]]:
    path = Path(path)
    if path.is_file():
        data = json.loads(path.read_text(encoding="utf-8"))
        return {c: (v if isinstance(v, dict) else {d["id"]: d for d in v}) for c, v in data.items() if c in COLLECTIONS}
    records: dict[str, dict[str, dict]] = {}
    for collection in COLLECTIONS:
        folder = path / collection
        if folder.is_dir():
            records[collection] = {
                f.stem: json.loads(f.read_text(encoding="utf-8")) for f in sorted(folder.glob("*.json"))
            }
    return records


def export_hub(store: Store, path: str | Path, bundle: bool = False) -> dict:
    path = Path(path)
    data = {c: {d["id"]: {k: v for k, v in d.items() if k not in ("id", "_version")} for d in store.list(c)}
            for c in COLLECTIONS}
    if bundle:
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(json.dumps(data, indent=2, ensure_ascii=False), encoding="utf-8")
    else:
        for collection, docs in data.items():
            folder = path / collection
            folder.mkdir(parents=True, exist_ok=True)
            for doc_id, doc in docs.items():
                (folder / f"{doc_id}.json").write_text(json.dumps(doc, indent=2, ensure_ascii=False), encoding="utf-8")
    return {c: len(d) for c, d in data.items()}


def export_csv(apps: list[dict], path: str | Path) -> Path:
    path = Path(path)
    path.parent.mkdir(parents=True, exist_ok=True)
    with path.open("w", newline="", encoding="utf-8") as fh:
        writer = csv.DictWriter(fh, fieldnames=CSV_FIELDS, extrasaction="ignore")
        writer.writeheader()
        for app in apps:
            writer.writerow({k: app.get(k, "") for k in CSV_FIELDS})
    return path


def _ics_escape(text: str) -> str:
    return text.replace("\\", "\\\\").replace(";", "\\;").replace(",", "\\,").replace("\n", "\\n")


def export_ics(apps: list[dict], path: str | Path) -> Path:
    """All-day calendar events for deadlines and follow-ups."""
    stamp = datetime.now(timezone.utc).strftime("%Y%m%dT%H%M%SZ")
    lines = ["BEGIN:VCALENDAR", "VERSION:2.0", "PRODID:-//jobpipe//EN", "CALSCALE:GREGORIAN"]
    for app in apps:
        for field, label in (("deadline", "Deadline"), ("followUp", "Follow up")):
            day = parse_date(app.get(field))
            if not day or app.get("status") in {"Skipped", "Rejected", "Withdrawn", "Ghosted"}:
                continue
            if field == "deadline" and app.get("status") not in {"Saved", "Ready"}:
                continue
            summary = f"{label}: {app.get('role', '')} at {app.get('company', '')}"
            lines += [
                "BEGIN:VEVENT",
                f"UID:{app['id']}-{field}@jobpipe",
                f"DTSTAMP:{stamp}",
                f"DTSTART;VALUE=DATE:{day.strftime('%Y%m%d')}",
                f"SUMMARY:{_ics_escape(summary)}",
                f"DESCRIPTION:{_ics_escape(app.get('link') or '')}",
                "END:VEVENT",
            ]
    lines.append("END:VCALENDAR")
    path = Path(path)
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text("\r\n".join(lines) + "\r\n", encoding="utf-8")
    return path
