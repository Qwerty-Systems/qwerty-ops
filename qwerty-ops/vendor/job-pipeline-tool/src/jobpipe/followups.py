"""Chaser: follow-up dates, ghosting, and drafted check-in messages (never sent)."""

from __future__ import annotations

from datetime import date

from .models import ACTIVE_STATUSES, FOLLOW_UP_DAYS, GHOSTED_DAYS, add_days, parse_date


def is_ghosted(app: dict, today: date) -> bool:
    applied = parse_date(app.get("dateApplied"))
    return app.get("status") == "Applied" and applied is not None and (today - applied).days >= GHOSTED_DAYS


def due_follow_ups(apps: list[dict], today: date) -> list[dict]:
    """Active applications whose follow-up date has arrived, excluding ones about to be ghosted."""
    due = []
    for app in apps:
        if app.get("status") not in ACTIVE_STATUSES or is_ghosted(app, today):
            continue
        follow = parse_date(app.get("followUp"))
        if follow is None and parse_date(app.get("dateApplied")):
            follow = parse_date(add_days(app["dateApplied"], FOLLOW_UP_DAYS))
        if follow and follow <= today:
            due.append({**app, "daysOverdue": (today - follow).days})
    return sorted(due, key=lambda a: -a["daysOverdue"])


def draft_check_in(app: dict, profile: dict) -> str:
    role, company = app.get("role", "the role"), app.get("company", "your team")
    applied = app.get("dateApplied") or "recently"
    greeting = f"Hi {app['contact'].split()[0]}," if app.get("contact") else "Hello,"
    stage = {
        "Applied": f"I applied for the {role} role on {applied} and wanted to check whether there is any update on next steps.",
        "Screening": f"Thank you again for the conversation about the {role} role. I wanted to check on next steps.",
        "Interview": f"Thank you for the interview for the {role} role. I enjoyed it and wanted to check on the timeline for a decision.",
    }.get(app.get("status"), f"I wanted to follow up on the {role} role.")
    return (f"Subject: {role} application, {profile.get('name', '')}\n\n{greeting}\n\n{stage} "
            f"I remain very interested in joining {company} and am happy to share anything else that would help.\n\n"
            f"Best regards,\n{profile.get('name', '')}\n{profile.get('email', '')}")
