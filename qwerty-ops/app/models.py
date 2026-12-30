"""Data layer for qwerty-ops, on SQLAlchemy Core so the same code runs
against Postgres in production and SQLite for local dev/tests.

Set DATABASE_URL to point at Postgres, e.g.
    postgresql+psycopg2://qwerty:secret@localhost:5432/qwerty_ops
With DATABASE_URL unset, falls back to a SQLite file under QWERTYOPS_HOME
(or ~/.qwerty-ops) — convenient for local dev and the test suite, same
default as before this migration.
"""
from __future__ import annotations

import json
import os
import time
import uuid
from dataclasses import dataclass, field
from pathlib import Path
from typing import Callable, Optional

from sqlalchemy import create_engine, text
from sqlalchemy.engine import Engine


def _database_url() -> str:
    url = os.environ.get("DATABASE_URL")
    if url:
        return url
    home = Path(os.environ.get("QWERTYOPS_HOME", str(Path.home() / ".qwerty-ops")))
    home.mkdir(parents=True, exist_ok=True)
    return f"sqlite:///{home / 'qwerty-ops.db'}"


def _make_engine() -> Engine:
    url = _database_url()
    kwargs = {"future": True}
    if url.startswith("sqlite"):
        kwargs["connect_args"] = {"check_same_thread": False}
    return create_engine(url, **kwargs)


ENGINE: Engine = _make_engine()

# Autoincrementing ids differ by backend only in their DDL spelling; every
# other table here uses the same app-generated text ids either way, so the
# schema below is identical across SQLite and Postgres.
_SCHEMA = """
CREATE TABLE IF NOT EXISTS ideas (
    id TEXT PRIMARY KEY,
    title TEXT NOT NULL,
    description TEXT,
    target_client_type TEXT,
    est_effort_days DOUBLE PRECISION,
    est_cost_kes DOUBLE PRECISION,
    est_revenue_year1_kes DOUBLE PRECISION,
    market_signal INTEGER,
    strategic_fit INTEGER,
    technical_fit INTEGER,
    notes TEXT,
    viability_score DOUBLE PRECISION,
    viability_verdict TEXT,
    viability_breakdown TEXT,
    status TEXT NOT NULL DEFAULT 'New',
    created_at DOUBLE PRECISION,
    updated_at DOUBLE PRECISION
);

CREATE TABLE IF NOT EXISTS projects (
    id TEXT PRIMARY KEY,
    idea_id TEXT REFERENCES ideas(id),
    name TEXT NOT NULL,
    client_name TEXT,
    itflow_client_id TEXT,
    status TEXT NOT NULL DEFAULT 'Planning',
    start_date TEXT,
    target_date TEXT,
    budget_kes DOUBLE PRECISION,
    notes TEXT,
    created_at DOUBLE PRECISION,
    updated_at DOUBLE PRECISION
);

CREATE TABLE IF NOT EXISTS tasks (
    id TEXT PRIMARY KEY,
    project_id TEXT NOT NULL REFERENCES projects(id),
    title TEXT NOT NULL,
    status TEXT NOT NULL DEFAULT 'Todo',
    due_date TEXT,
    notes TEXT,
    created_at DOUBLE PRECISION,
    updated_at DOUBLE PRECISION
);

CREATE TABLE IF NOT EXISTS leads (
    id TEXT PRIMARY KEY,
    name TEXT NOT NULL,
    source TEXT,
    contact TEXT,
    interest TEXT,
    status TEXT NOT NULL DEFAULT 'New',
    itflow_client_id TEXT,
    notes TEXT,
    created_at DOUBLE PRECISION,
    updated_at DOUBLE PRECISION
);

CREATE TABLE IF NOT EXISTS audit_log (
    id TEXT PRIMARY KEY,
    entity TEXT NOT NULL,
    entity_id TEXT NOT NULL,
    action TEXT NOT NULL,
    detail TEXT,
    at DOUBLE PRECISION
);

CREATE TABLE IF NOT EXISTS approvals (
    id TEXT PRIMARY KEY,
    kind TEXT NOT NULL,
    entity TEXT,
    entity_id TEXT,
    summary TEXT NOT NULL,
    diff TEXT NOT NULL,
    apply_fn TEXT NOT NULL,
    apply_args TEXT NOT NULL,
    status TEXT NOT NULL DEFAULT 'pending',
    created_at DOUBLE PRECISION,
    decided_at DOUBLE PRECISION,
    expires_at DOUBLE PRECISION
);

CREATE TABLE IF NOT EXISTS finance_transactions (
    id TEXT PRIMARY KEY,
    occurred_at DOUBLE PRECISION,
    mpesa_type TEXT,
    counterparty TEXT,
    account_or_phone TEXT,
    mpesa_code TEXT,
    amount_kes DOUBLE PRECISION NOT NULL,
    fee_kes DOUBLE PRECISION,
    balance_after_kes DOUBLE PRECISION,
    direction TEXT NOT NULL,
    category TEXT NOT NULL DEFAULT 'Uncategorized',
    source TEXT NOT NULL DEFAULT 'sms_stat',
    sender_address TEXT,
    raw_sms TEXT,
    created_at DOUBLE PRECISION
);

CREATE TABLE IF NOT EXISTS notes (
    id TEXT PRIMARY KEY,
    title TEXT NOT NULL,
    body TEXT,
    created_at DOUBLE PRECISION,
    updated_at DOUBLE PRECISION
);

CREATE TABLE IF NOT EXISTS time_entries (
    id TEXT PRIMARY KEY,
    task_id TEXT NOT NULL REFERENCES tasks(id),
    minutes DOUBLE PRECISION NOT NULL,
    note TEXT,
    logged_at DOUBLE PRECISION,
    created_at DOUBLE PRECISION
);

CREATE TABLE IF NOT EXISTS conversations (
    id TEXT PRIMARY KEY,
    title TEXT NOT NULL DEFAULT '',
    created_at DOUBLE PRECISION,
    updated_at DOUBLE PRECISION
);

CREATE TABLE IF NOT EXISTS chat_messages (
    id TEXT PRIMARY KEY,
    conversation_id TEXT NOT NULL REFERENCES conversations(id),
    role TEXT NOT NULL,
    content TEXT NOT NULL DEFAULT '',
    sources TEXT,
    status TEXT NOT NULL DEFAULT 'complete',
    job_id TEXT,
    created_at DOUBLE PRECISION
);
"""


def init_db() -> None:
    with ENGINE.begin() as c:
        for stmt in _SCHEMA.strip().split(";\n\n"):
            stmt = stmt.strip()
            if stmt:
                c.execute(text(stmt))


def _rows(result) -> list[dict]:
    return [dict(r._mapping) for r in result]


def _row(result) -> Optional[dict]:
    r = result.first()
    return dict(r._mapping) if r else None


def new_id(prefix: str) -> str:
    return f"{prefix}_{uuid.uuid4().hex[:10]}"


def now() -> float:
    return time.time()


def log(entity: str, entity_id: str, action: str, detail: str = "") -> None:
    with ENGINE.begin() as c:
        c.execute(
            text("INSERT INTO audit_log (id, entity, entity_id, action, detail, at) "
                 "VALUES (:id, :entity, :entity_id, :action, :detail, :at)"),
            {"id": new_id("log"), "entity": entity, "entity_id": entity_id,
             "action": action, "detail": detail, "at": now()},
        )


# ---------------------------------------------------------------- ideas ----

VIABILITY_WEIGHTS = {
    "market_signal": 0.30,
    "strategic_fit": 0.20,
    "technical_fit": 0.20,
    "roi": 0.20,
    "effort_inverse": 0.10,
}


def score_viability(
    market_signal: int,
    strategic_fit: int,
    technical_fit: int,
    est_effort_days: Optional[float],
    est_cost_kes: Optional[float],
    est_revenue_year1_kes: Optional[float],
) -> tuple[float, str, dict]:
    """A transparent, explainable 0-100 score. Treat it as a first pass,
    same philosophy as jobpipe's fit scoring: good for triage, not gospel.
    """
    ms = max(0, min(10, market_signal)) * 10
    sf = max(0, min(10, strategic_fit)) * 10
    tf = max(0, min(10, technical_fit)) * 10

    roi = 50.0  # unknown -> neutral
    if est_cost_kes and est_cost_kes > 0 and est_revenue_year1_kes is not None:
        ratio = est_revenue_year1_kes / est_cost_kes
        # 0x -> 0, 1x -> 50, 3x+ -> 100
        roi = max(0.0, min(100.0, ratio / 3 * 100))

    effort_inv = 50.0
    if est_effort_days is not None:
        # 5 days -> ~95, 30 days -> ~50, 90+ days -> ~10
        effort_inv = max(5.0, min(100.0, 100 - (est_effort_days / 90 * 90)))

    parts = {
        "market_signal": ms,
        "strategic_fit": sf,
        "technical_fit": tf,
        "roi": roi,
        "effort_inverse": effort_inv,
    }
    score = sum(parts[k] * VIABILITY_WEIGHTS[k] for k in parts)
    score = round(score, 1)

    if score >= 70:
        verdict = "Pursue"
    elif score >= 50:
        verdict = "Explore further"
    else:
        verdict = "Park"

    return score, verdict, parts


@dataclass
class Idea:
    title: str
    description: str = ""
    target_client_type: str = ""
    est_effort_days: Optional[float] = None
    est_cost_kes: Optional[float] = None
    est_revenue_year1_kes: Optional[float] = None
    market_signal: int = 5
    strategic_fit: int = 5
    technical_fit: int = 5
    notes: str = ""
    status: str = "New"
    id: str = field(default_factory=lambda: new_id("idea"))


def create_idea(idea: Idea) -> dict:
    score, verdict, breakdown = score_viability(
        idea.market_signal,
        idea.strategic_fit,
        idea.technical_fit,
        idea.est_effort_days,
        idea.est_cost_kes,
        idea.est_revenue_year1_kes,
    )
    t = now()
    with ENGINE.begin() as c:
        c.execute(
            text("""INSERT INTO ideas (id, title, description, target_client_type, est_effort_days,
               est_cost_kes, est_revenue_year1_kes, market_signal, strategic_fit, technical_fit,
               notes, viability_score, viability_verdict, viability_breakdown, status,
               created_at, updated_at)
               VALUES (:id, :title, :description, :target_client_type, :est_effort_days,
               :est_cost_kes, :est_revenue_year1_kes, :market_signal, :strategic_fit, :technical_fit,
               :notes, :viability_score, :viability_verdict, :viability_breakdown, :status,
               :created_at, :updated_at)"""),
            {
                "id": idea.id, "title": idea.title, "description": idea.description,
                "target_client_type": idea.target_client_type,
                "est_effort_days": idea.est_effort_days, "est_cost_kes": idea.est_cost_kes,
                "est_revenue_year1_kes": idea.est_revenue_year1_kes,
                "market_signal": idea.market_signal, "strategic_fit": idea.strategic_fit,
                "technical_fit": idea.technical_fit, "notes": idea.notes,
                "viability_score": score, "viability_verdict": verdict,
                "viability_breakdown": str(breakdown), "status": idea.status,
                "created_at": t, "updated_at": t,
            },
        )
    log("idea", idea.id, "created", idea.title)
    return get_idea(idea.id)


def get_idea(idea_id: str) -> Optional[dict]:
    with ENGINE.connect() as c:
        return _row(c.execute(text("SELECT * FROM ideas WHERE id=:id"), {"id": idea_id}))


def list_ideas(status: Optional[str] = None) -> list[dict]:
    with ENGINE.connect() as c:
        if status:
            result = c.execute(
                text("SELECT * FROM ideas WHERE status=:status ORDER BY viability_score DESC"),
                {"status": status},
            )
        else:
            result = c.execute(text("SELECT * FROM ideas ORDER BY viability_score DESC"))
        return _rows(result)


def rescore_idea(idea_id: str, **overrides) -> Optional[dict]:
    idea = get_idea(idea_id)
    if not idea:
        return None
    idea.update(overrides)
    score, verdict, breakdown = score_viability(
        idea["market_signal"], idea["strategic_fit"], idea["technical_fit"],
        idea["est_effort_days"], idea["est_cost_kes"], idea["est_revenue_year1_kes"],
    )
    with ENGINE.begin() as c:
        c.execute(
            text("""UPDATE ideas SET market_signal=:market_signal, strategic_fit=:strategic_fit,
               technical_fit=:technical_fit, est_effort_days=:est_effort_days,
               est_cost_kes=:est_cost_kes, est_revenue_year1_kes=:est_revenue_year1_kes,
               viability_score=:viability_score, viability_verdict=:viability_verdict,
               viability_breakdown=:viability_breakdown, updated_at=:updated_at
               WHERE id=:id"""),
            {"market_signal": idea["market_signal"], "strategic_fit": idea["strategic_fit"],
             "technical_fit": idea["technical_fit"], "est_effort_days": idea["est_effort_days"],
             "est_cost_kes": idea["est_cost_kes"], "est_revenue_year1_kes": idea["est_revenue_year1_kes"],
             "viability_score": score, "viability_verdict": verdict,
             "viability_breakdown": str(breakdown), "updated_at": now(), "id": idea_id},
        )
    log("idea", idea_id, "rescored", f"{verdict} ({score})")
    return get_idea(idea_id)


def set_idea_status(idea_id: str, status: str) -> Optional[dict]:
    with ENGINE.begin() as c:
        c.execute(text("UPDATE ideas SET status=:status, updated_at=:updated_at WHERE id=:id"),
                  {"status": status, "updated_at": now(), "id": idea_id})
    log("idea", idea_id, "status", status)
    return get_idea(idea_id)


def promote_idea_to_project(idea_id: str, client_name: str = "") -> Optional[dict]:
    """Turn a viable idea into a tracked project. Lives in models.py (rather
    than only as an MCP tool) so it can also be called as an approval's
    apply_fn — see the approvals section below."""
    idea = get_idea(idea_id)
    if not idea:
        return None
    project = create_project(name=idea["title"], idea_id=idea_id, client_name=client_name)
    set_idea_status(idea_id, "Promoted")
    return project


# ------------------------------------------------------------- projects ----

def create_project(
    name: str, idea_id: Optional[str] = None, client_name: str = "",
    itflow_client_id: str = "", start_date: str = "", target_date: str = "",
    budget_kes: Optional[float] = None, notes: str = "",
) -> dict:
    pid = new_id("proj")
    t = now()
    with ENGINE.begin() as c:
        c.execute(
            text("""INSERT INTO projects (id, idea_id, name, client_name, itflow_client_id,
               status, start_date, target_date, budget_kes, notes, created_at, updated_at)
               VALUES (:id, :idea_id, :name, :client_name, :itflow_client_id,
               :status, :start_date, :target_date, :budget_kes, :notes, :created_at, :updated_at)"""),
            {"id": pid, "idea_id": idea_id, "name": name, "client_name": client_name,
             "itflow_client_id": itflow_client_id, "status": "Planning",
             "start_date": start_date, "target_date": target_date,
             "budget_kes": budget_kes, "notes": notes, "created_at": t, "updated_at": t},
        )
    log("project", pid, "created", name)
    return get_project(pid)


def get_project(project_id: str) -> Optional[dict]:
    with ENGINE.connect() as c:
        row = _row(c.execute(text("SELECT * FROM projects WHERE id=:id"), {"id": project_id}))
        if not row:
            return None
        row["tasks"] = _rows(c.execute(
            text("SELECT * FROM tasks WHERE project_id=:id ORDER BY created_at"),
            {"id": project_id},
        ))
    for t in row["tasks"]:
        t["time_minutes"] = task_time_total_minutes(t["id"])
    row["time_minutes"] = project_time_total_minutes(project_id)
    return row


def list_projects(status: Optional[str] = None) -> list[dict]:
    with ENGINE.connect() as c:
        if status:
            result = c.execute(
                text("SELECT * FROM projects WHERE status=:status ORDER BY updated_at DESC"),
                {"status": status},
            )
        else:
            result = c.execute(text("SELECT * FROM projects ORDER BY updated_at DESC"))
        return _rows(result)


def set_project_status(project_id: str, status: str, note: str = "") -> Optional[dict]:
    with ENGINE.begin() as c:
        c.execute(text("UPDATE projects SET status=:status, updated_at=:updated_at WHERE id=:id"),
                  {"status": status, "updated_at": now(), "id": project_id})
    log("project", project_id, "status", f"{status} {note}".strip())
    return get_project(project_id)


def get_task(task_id: str) -> Optional[dict]:
    with ENGINE.connect() as c:
        return _row(c.execute(text("SELECT * FROM tasks WHERE id=:id"), {"id": task_id}))


def add_task(project_id: str, title: str, due_date: str = "", notes: str = "") -> dict:
    tid = new_id("task")
    t = now()
    with ENGINE.begin() as c:
        c.execute(
            text("INSERT INTO tasks (id, project_id, title, status, due_date, notes, created_at, updated_at) "
                 "VALUES (:id, :project_id, :title, :status, :due_date, :notes, :created_at, :updated_at)"),
            {"id": tid, "project_id": project_id, "title": title, "status": "Todo",
             "due_date": due_date, "notes": notes, "created_at": t, "updated_at": t},
        )
    log("task", tid, "created", title)
    # Every sibling create_* function (create_idea, create_lead,
    # create_project) returns the row it just created, not its parent --
    # this used to return get_project(project_id) instead, so a caller
    # reading ["id"] off the result got the *project's* id back, not the
    # new task's. Anything that captured that id to act on next (set its
    # status, say) was silently updating zero rows -- found by hand while
    # checking the new dashboard's per-project progress bar against a
    # freshly added, freshly completed task.
    return get_task(tid)


def set_task_status(task_id: str, status: str) -> None:
    with ENGINE.begin() as c:
        c.execute(text("UPDATE tasks SET status=:status, updated_at=:updated_at WHERE id=:id"),
                  {"status": status, "updated_at": now(), "id": task_id})
    log("task", task_id, "status", status)


# ---------------------------------------------------------------- leads ----

def create_lead(name: str, source: str = "", contact: str = "", interest: str = "", notes: str = "") -> dict:
    lid = new_id("lead")
    t = now()
    with ENGINE.begin() as c:
        c.execute(
            text("""INSERT INTO leads (id, name, source, contact, interest, status, notes, created_at, updated_at)
               VALUES (:id, :name, :source, :contact, :interest, :status, :notes, :created_at, :updated_at)"""),
            {"id": lid, "name": name, "source": source, "contact": contact, "interest": interest,
             "status": "New", "notes": notes, "created_at": t, "updated_at": t},
        )
    log("lead", lid, "created", name)
    return get_lead(lid)


def get_lead(lead_id: str) -> Optional[dict]:
    with ENGINE.connect() as c:
        return _row(c.execute(text("SELECT * FROM leads WHERE id=:id"), {"id": lead_id}))


def list_leads(status: Optional[str] = None) -> list[dict]:
    with ENGINE.connect() as c:
        if status:
            result = c.execute(
                text("SELECT * FROM leads WHERE status=:status ORDER BY updated_at DESC"),
                {"status": status},
            )
        else:
            result = c.execute(text("SELECT * FROM leads ORDER BY updated_at DESC"))
        return _rows(result)


def set_lead_status(lead_id: str, status: str, itflow_client_id: str = "") -> Optional[dict]:
    with ENGINE.begin() as c:
        if itflow_client_id:
            c.execute(
                text("UPDATE leads SET status=:status, itflow_client_id=:itflow_client_id, "
                     "updated_at=:updated_at WHERE id=:id"),
                {"status": status, "itflow_client_id": itflow_client_id, "updated_at": now(), "id": lead_id},
            )
        else:
            c.execute(text("UPDATE leads SET status=:status, updated_at=:updated_at WHERE id=:id"),
                      {"status": status, "updated_at": now(), "id": lead_id})
    log("lead", lead_id, "status", status)
    return get_lead(lead_id)


# ---------------------------------------------------------------- notes ----
# The freestanding-note model Capture.dc.html's "Note" kind needed -- see
# app/templates/capture.html, which used to disable that button with "no
# freestanding-note model yet".

def create_note(title: str, body: str = "") -> dict:
    nid = new_id("note")
    t = now()
    with ENGINE.begin() as c:
        c.execute(
            text("INSERT INTO notes (id, title, body, created_at, updated_at) "
                 "VALUES (:id, :title, :body, :created_at, :updated_at)"),
            {"id": nid, "title": title, "body": body, "created_at": t, "updated_at": t},
        )
    log("note", nid, "created", title)
    return get_note(nid)


def get_note(note_id: str) -> Optional[dict]:
    with ENGINE.connect() as c:
        return _row(c.execute(text("SELECT * FROM notes WHERE id=:id"), {"id": note_id}))


def list_notes() -> list[dict]:
    with ENGINE.connect() as c:
        return _rows(c.execute(text("SELECT * FROM notes ORDER BY updated_at DESC")))


# --------------------------------------------------------- time entries ----
# Manual time log against a task -- the honest equivalent Capture.dc.html's
# "Time" kind pointed to instead of a real time-tracking model (there's
# still no start/stop timer, just a logged amount, same as jotting it down
# after the fact).

def log_time(task_id: str, minutes: float, note: str = "") -> dict:
    eid = new_id("time")
    t = now()
    with ENGINE.begin() as c:
        c.execute(
            text("INSERT INTO time_entries (id, task_id, minutes, note, logged_at, created_at) "
                 "VALUES (:id, :task_id, :minutes, :note, :logged_at, :created_at)"),
            {"id": eid, "task_id": task_id, "minutes": minutes, "note": note,
             "logged_at": t, "created_at": t},
        )
    log("time_entry", eid, "logged", f"{minutes}m on task {task_id}")
    with ENGINE.connect() as c:
        return _row(c.execute(text("SELECT * FROM time_entries WHERE id=:id"), {"id": eid}))


def list_time_entries(task_id: str) -> list[dict]:
    with ENGINE.connect() as c:
        return _rows(c.execute(
            text("SELECT * FROM time_entries WHERE task_id=:task_id ORDER BY logged_at DESC"),
            {"task_id": task_id},
        ))


def task_time_total_minutes(task_id: str) -> float:
    with ENGINE.connect() as c:
        row = _row(c.execute(
            text("SELECT COALESCE(SUM(minutes), 0) AS total FROM time_entries WHERE task_id=:task_id"),
            {"task_id": task_id},
        ))
    return row["total"] if row else 0.0


def project_time_total_minutes(project_id: str) -> float:
    with ENGINE.connect() as c:
        row = _row(c.execute(
            text("""SELECT COALESCE(SUM(te.minutes), 0) AS total
                     FROM time_entries te JOIN tasks t ON t.id = te.task_id
                     WHERE t.project_id=:project_id"""),
            {"project_id": project_id},
        ))
    return row["total"] if row else 0.0


def digest() -> dict:
    """One snapshot: what needs attention right now."""
    ideas = list_ideas()
    projects = list_projects()
    leads = list_leads()
    pending_approvals = list_approvals("pending")
    return {
        "ideas_to_review": [i for i in ideas if i["status"] == "New"],
        "top_ideas": [i for i in ideas if i["viability_verdict"] == "Pursue"][:5],
        "active_projects": [p for p in projects if p["status"] == "Active"],
        "stale_projects": [p for p in projects if p["status"] == "Planning"],
        "open_leads": [l for l in leads if l["status"] not in ("Won", "Lost")],
        "pending_approvals": pending_approvals,
        "counts": {
            "ideas": len(ideas), "projects": len(projects), "leads": len(leads),
            "pending_approvals": len(pending_approvals),
        },
    }


# ----------------------------------------------------------- approvals ----
#
# The design spec's Approvals screen: every pending agent write goes
# through a record here (what it is, a human-readable diff, and what
# function + args would actually apply it) rather than being applied
# straight away. A human (or the dashboard) decides; a pending approval
# that nobody decides on expires after `expires_in_days` (default 7) and
# is never applied. APPLY_REGISTRY is intentionally an allowlist — only
# functions named here can ever be invoked by an approval's apply_fn, so
# a bad or malicious apply_fn string can't call arbitrary code.

APPLY_REGISTRY: dict[str, Callable[..., object]] = {
    "set_idea_status": set_idea_status,
    "promote_idea_to_project": promote_idea_to_project,
    "set_project_status": set_project_status,
    "set_lead_status": set_lead_status,
}


def _enrich_approval(row: Optional[dict]) -> Optional[dict]:
    if not row:
        return None
    try:
        row["apply_args"] = json.loads(row["apply_args"]) if row["apply_args"] else {}
    except (TypeError, ValueError):
        pass  # leave as the raw string if it somehow isn't valid JSON
    return row


def request_approval(
    kind: str,
    summary: str,
    diff: str,
    apply_fn: str,
    apply_args: Optional[dict] = None,
    entity: str = "",
    entity_id: str = "",
    expires_in_days: float = 7,
) -> dict:
    """Propose a write for a human to approve, instead of applying it now.

    apply_fn must be a key in APPLY_REGISTRY (checked here, not just at
    decide time, so a bad proposal fails fast rather than sitting pending
    until someone approves something that can't actually run).
    """
    if apply_fn not in APPLY_REGISTRY:
        raise ValueError(
            f"apply_fn {apply_fn!r} isn't in APPLY_REGISTRY "
            f"({', '.join(sorted(APPLY_REGISTRY))})"
        )
    aid = new_id("appr")
    t = now()
    with ENGINE.begin() as c:
        c.execute(
            text("""INSERT INTO approvals
               (id, kind, entity, entity_id, summary, diff, apply_fn, apply_args,
                status, created_at, decided_at, expires_at)
               VALUES
               (:id, :kind, :entity, :entity_id, :summary, :diff, :apply_fn, :apply_args,
                :status, :created_at, NULL, :expires_at)"""),
            {"id": aid, "kind": kind, "entity": entity, "entity_id": entity_id,
             "summary": summary, "diff": diff, "apply_fn": apply_fn,
             "apply_args": json.dumps(apply_args or {}), "status": "pending",
             "created_at": t, "expires_at": t + expires_in_days * 86400},
        )
    log("approval", aid, "requested", summary)
    return get_approval(aid)


def get_approval(approval_id: str) -> Optional[dict]:
    _expire_stale_approvals()
    with ENGINE.connect() as c:
        return _enrich_approval(
            _row(c.execute(text("SELECT * FROM approvals WHERE id=:id"), {"id": approval_id}))
        )


def list_approvals(status: Optional[str] = None) -> list[dict]:
    _expire_stale_approvals()
    with ENGINE.connect() as c:
        if status:
            result = c.execute(
                text("SELECT * FROM approvals WHERE status=:status ORDER BY created_at DESC"),
                {"status": status},
            )
        else:
            result = c.execute(text("SELECT * FROM approvals ORDER BY created_at DESC"))
        return [_enrich_approval(r) for r in _rows(result)]


def _expire_stale_approvals() -> None:
    with ENGINE.begin() as c:
        c.execute(
            text("UPDATE approvals SET status='expired', decided_at=:t "
                 "WHERE status='pending' AND expires_at IS NOT NULL AND expires_at < :t"),
            {"t": now()},
        )


def decide_approval(approval_id: str, decision: str, note: str = "") -> Optional[dict]:
    """decision: 'approve' or 'reject'. Approving actually calls the
    registered apply_fn with apply_args and records whether it succeeded;
    rejecting just closes the request out."""
    if decision not in ("approve", "reject"):
        raise ValueError("decision must be 'approve' or 'reject'")

    approval = get_approval(approval_id)
    if not approval:
        return None
    if approval["status"] != "pending":
        return approval  # already decided or expired; decide_approval is not retroactive

    if decision == "reject":
        with ENGINE.begin() as c:
            c.execute(
                text("UPDATE approvals SET status='rejected', decided_at=:t WHERE id=:id"),
                {"t": now(), "id": approval_id},
            )
        log("approval", approval_id, "rejected", note)
        return get_approval(approval_id)

    # decision == "approve"
    fn = APPLY_REGISTRY.get(approval["apply_fn"])
    if fn is None:
        status, detail = "failed", f"apply_fn {approval['apply_fn']!r} is no longer registered"
    else:
        try:
            fn(**approval["apply_args"])
            status, detail = "applied", note
        except Exception as exc:  # noqa: BLE001 - surface any apply failure on the record
            status, detail = "failed", f"{type(exc).__name__}: {exc}"

    with ENGINE.begin() as c:
        c.execute(
            text("UPDATE approvals SET status=:status, decided_at=:t WHERE id=:id"),
            {"status": status, "t": now(), "id": approval_id},
        )
    log("approval", approval_id, status, detail)
    return get_approval(approval_id)
