"""Schema constants shared with the Job Application Hub (claude.ai artifact).

The field names match the hub's `applications`, `answers`, `runs` and `routine`
collections exactly, so records round-trip between the hub and this tool.
"""

from __future__ import annotations

import re
from datetime import date, datetime, timedelta, timezone

STATUSES = [
    "Saved", "Ready", "Applied", "Screening", "Interview",
    "Offer", "Rejected", "Skipped", "Withdrawn", "Ghosted",
]
ACTIVE_STATUSES = {"Applied", "Screening", "Interview"}
CLOSED_STATUSES = {"Offer", "Rejected", "Skipped", "Withdrawn", "Ghosted"}
APPROVALS = ["", "pending", "approved", "rejected"]
MET_VALUES = ["yes", "partial", "no", "unknown"]
ADDED_BY = ["manual", "automation"]

APPLICATION_FIELDS = [
    "role", "company", "link", "source", "location", "salary", "listing", "deadline",
    "status", "approval", "decidedAt", "fitScore", "fitNotes", "gaps", "requirements",
    "questions", "cvUrl", "coverUrl", "cvText", "coverText", "docs", "formAnswers",
    "dateApplied", "followUp", "followUps", "contact", "notes", "addedBy",
    "createdAt", "updatedAt",
]
LIST_FIELDS = {"requirements", "questions", "docs", "formAnswers", "followUps"}

FOLLOW_UP_DAYS = 7
GHOSTED_DAYS = 21


def now_iso() -> str:
    return datetime.now(timezone.utc).replace(microsecond=0).isoformat().replace("+00:00", "Z")


def today() -> date:
    return date.today()


def parse_date(value: str | None) -> date | None:
    if not value:
        return None
    try:
        return date.fromisoformat(str(value)[:10])
    except ValueError:
        return None


def add_days(day: date | str, days: int) -> str:
    base = parse_date(day) if isinstance(day, str) else day
    return (base + timedelta(days=days)).isoformat()


def slugify(*parts: str) -> str:
    text = "-".join(p for p in parts if p)
    text = re.sub(r"[^a-zA-Z0-9]+", "-", text.lower()).strip("-")
    return text[:80] or "job"


def validate_application(doc: dict) -> list[str]:
    """Return a list of schema problems (empty when valid)."""
    problems = []
    if not doc.get("role"):
        problems.append("role is required")
    if not doc.get("company"):
        problems.append("company is required")
    if doc.get("status") and doc["status"] not in STATUSES:
        problems.append(f"status must be one of {STATUSES}")
    if doc.get("approval", "") not in APPROVALS:
        problems.append(f"approval must be one of {APPROVALS}")
    score = doc.get("fitScore")
    if score not in (None, "") and not (isinstance(score, (int, float)) and 0 <= score <= 100):
        problems.append("fitScore must be a number from 0 to 100")
    for req in doc.get("requirements") or []:
        if not isinstance(req, dict) or req.get("met", "unknown") not in MET_VALUES:
            problems.append(f"requirements entries need {{text, met}} with met in {MET_VALUES}")
            break
    for answer in doc.get("formAnswers") or []:
        if not isinstance(answer, dict) or not answer.get("q"):
            problems.append("formAnswers entries need {q, a}")
            break
    for field in ("deadline", "dateApplied", "followUp"):
        if doc.get(field) and parse_date(doc[field]) is None:
            problems.append(f"{field} must be YYYY-MM-DD")
    return problems
