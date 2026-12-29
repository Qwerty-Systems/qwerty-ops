"""The candidate profile: the single source of truth for every document and answer."""

from __future__ import annotations

import json
from datetime import date
from pathlib import Path

# Facts the tools must never guess. Answers that need them are returned as
# "needs candidate" items until the person records them with `set_fact`.
FACT_KEYS = {
    "salary_expectation": "Salary expectation (currency, amount, monthly or annual)",
    "current_salary": "Current salary",
    "notice_period": "Notice period",
    "work_authorisation": "Work authorisation / visa sponsorship needs outside Kenya",
    "relocation": "Willingness and limits for relocation",
    "availability": "Earliest start date and weekly availability",
    "references": "Referees who can be contacted",
    "ai_tools": "AI coding tools used and a concrete example",
    "llm_features": "LLM features shipped in production, if any",
    "incident_story": "A real production incident story",
    "design_story": "A design-from-scratch story",
    "metrics": "Quantified achievements (users, uptime, latency, cost)",
    "hourly_rate": "Hourly or daily contract rate",
    "gender_or_demographics": "Optional demographic questions (answer only if the candidate chooses)",
}


def load_profile(path: str | Path) -> dict:
    path = Path(path)
    if not path.exists():
        raise FileNotFoundError(
            f"No profile at {path}. Run `jobpipe init --profile <your profile.json>` first."
        )
    return json.loads(path.read_text(encoding="utf-8"))


def save_profile(path: str | Path, profile: dict) -> None:
    Path(path).write_text(json.dumps(profile, indent=2, ensure_ascii=False), encoding="utf-8")


def years_of_experience(profile: dict, today: date | None = None) -> int:
    """Whole years since career_start, rounded to the nearest year."""
    start = profile.get("career_start")
    if not start:
        return int(profile.get("years_experience") or 0)
    y, m = (int(x) for x in start.split("-")[:2])
    today = today or date.today()
    months = (today.year - y) * 12 + (today.month - m)
    return max(0, round(months / 12))


def corpus(profile: dict) -> str:
    """Everything the profile states, as one lowercase string, for fact checks."""
    return json.dumps(profile, ensure_ascii=False).lower()


def format_period(start: str, end: str) -> str:
    def fmt(value: str) -> str:
        if not value or value == "present":
            return "present"
        months = ["Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec"]
        parts = value.split("-")
        return f"{months[int(parts[1]) - 1]} {parts[0]}" if len(parts) > 1 else parts[0]

    return f"{fmt(start)} to {fmt(end)}"
