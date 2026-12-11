"""SQLite schema and dataclasses for qwerty-ops.

One file, no ORM: this is a thin, easy-to-read data layer, matching the
spirit of jobpipe's store.py. Swap in SQLAlchemy later if it grows.
"""
from __future__ import annotations

import sqlite3
import time
import uuid
from dataclasses import dataclass, field, asdict
from pathlib import Path
from typing import Optional

DB_PATH = Path(__import__("os").environ.get("QWERTYOPS_HOME", str(Path.home() / ".qwerty-ops"))) / "qwerty-ops.db"


def _conn() -> sqlite3.Connection:
    DB_PATH.parent.mkdir(parents=True, exist_ok=True)
    c = sqlite3.connect(DB_PATH)
    c.row_factory = sqlite3.Row
    c.execute("PRAGMA foreign_keys = ON")
    return c


def init_db() -> None:
    with _conn() as c:
        c.executescript(
            """
            CREATE TABLE IF NOT EXISTS ideas (
                id TEXT PRIMARY KEY,
                title TEXT NOT NULL,
                description TEXT,
                target_client_type TEXT,
                est_effort_days REAL,
                est_cost_kes REAL,
                est_revenue_year1_kes REAL,
                market_signal INTEGER,
                strategic_fit INTEGER,
                technical_fit INTEGER,
                notes TEXT,
                viability_score REAL,
                viability_verdict TEXT,
                viability_breakdown TEXT,
                status TEXT NOT NULL DEFAULT 'New',
                created_at REAL,
                updated_at REAL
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
                budget_kes REAL,
                notes TEXT,
                created_at REAL,
                updated_at REAL
            );

            CREATE TABLE IF NOT EXISTS tasks (
                id TEXT PRIMARY KEY,
                project_id TEXT NOT NULL REFERENCES projects(id),
                title TEXT NOT NULL,
                status TEXT NOT NULL DEFAULT 'Todo',
                due_date TEXT,
                notes TEXT,
                created_at REAL,
                updated_at REAL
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
                created_at REAL,
                updated_at REAL
            );

            CREATE TABLE IF NOT EXISTS audit_log (
                id TEXT PRIMARY KEY,
                entity TEXT NOT NULL,
                entity_id TEXT NOT NULL,
                action TEXT NOT NULL,
                detail TEXT,
                at REAL
            );
            """
        )


def new_id(prefix: str) -> str:
    return f"{prefix}_{uuid.uuid4().hex[:10]}"


def now() -> float:
    return time.time()


def log(entity: str, entity_id: str, action: str, detail: str = "") -> None:
    with _conn() as c:
        c.execute(
            "INSERT INTO audit_log (id, entity, entity_id, action, detail, at) VALUES (?,?,?,?,?,?)",
            (new_id("log"), entity, entity_id, action, detail, now()),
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
    with _conn() as c:
        c.execute(
            """INSERT INTO ideas (id, title, description, target_client_type, est_effort_days,
               est_cost_kes, est_revenue_year1_kes, market_signal, strategic_fit, technical_fit,
               notes, viability_score, viability_verdict, viability_breakdown, status,
               created_at, updated_at)
               VALUES (?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?)""",
            (
                idea.id, idea.title, idea.description, idea.target_client_type,
                idea.est_effort_days, idea.est_cost_kes, idea.est_revenue_year1_kes,
                idea.market_signal, idea.strategic_fit, idea.technical_fit, idea.notes,
                score, verdict, str(breakdown), idea.status, t, t,
            ),
        )
    log("idea", idea.id, "created", idea.title)
    return get_idea(idea.id)


def get_idea(idea_id: str) -> Optional[dict]:
    with _conn() as c:
        row = c.execute("SELECT * FROM ideas WHERE id=?", (idea_id,)).fetchone()
        return dict(row) if row else None


def list_ideas(status: Optional[str] = None) -> list[dict]:
    with _conn() as c:
        if status:
            rows = c.execute(
                "SELECT * FROM ideas WHERE status=? ORDER BY viability_score DESC", (status,)
            ).fetchall()
        else:
            rows = c.execute("SELECT * FROM ideas ORDER BY viability_score DESC").fetchall()
        return [dict(r) for r in rows]


def rescore_idea(idea_id: str, **overrides) -> Optional[dict]:
    idea = get_idea(idea_id)
    if not idea:
        return None
    idea.update(overrides)
    score, verdict, breakdown = score_viability(
        idea["market_signal"], idea["strategic_fit"], idea["technical_fit"],
        idea["est_effort_days"], idea["est_cost_kes"], idea["est_revenue_year1_kes"],
    )
    with _conn() as c:
        c.execute(
            """UPDATE ideas SET market_signal=?, strategic_fit=?, technical_fit=?,
               est_effort_days=?, est_cost_kes=?, est_revenue_year1_kes=?,
               viability_score=?, viability_verdict=?, viability_breakdown=?, updated_at=?
               WHERE id=?""",
            (idea["market_signal"], idea["strategic_fit"], idea["technical_fit"],
             idea["est_effort_days"], idea["est_cost_kes"], idea["est_revenue_year1_kes"],
             score, verdict, str(breakdown), now(), idea_id),
        )
    log("idea", idea_id, "rescored", f"{verdict} ({score})")
    return get_idea(idea_id)


def set_idea_status(idea_id: str, status: str) -> Optional[dict]:
    with _conn() as c:
        c.execute("UPDATE ideas SET status=?, updated_at=? WHERE id=?", (status, now(), idea_id))
    log("idea", idea_id, "status", status)
    return get_idea(idea_id)


# ------------------------------------------------------------- projects ----

def create_project(
    name: str, idea_id: Optional[str] = None, client_name: str = "",
    itflow_client_id: str = "", start_date: str = "", target_date: str = "",
    budget_kes: Optional[float] = None, notes: str = "",
) -> dict:
    pid = new_id("proj")
    t = now()
    with _conn() as c:
        c.execute(
            """INSERT INTO projects (id, idea_id, name, client_name, itflow_client_id,
               status, start_date, target_date, budget_kes, notes, created_at, updated_at)
               VALUES (?,?,?,?,?,?,?,?,?,?,?,?)""",
            (pid, idea_id, name, client_name, itflow_client_id, "Planning",
             start_date, target_date, budget_kes, notes, t, t),
        )
    log("project", pid, "created", name)
    return get_project(pid)


def get_project(project_id: str) -> Optional[dict]:
    with _conn() as c:
        row = c.execute("SELECT * FROM projects WHERE id=?", (project_id,)).fetchone()
        if not row:
            return None
        proj = dict(row)
        proj["tasks"] = [dict(r) for r in c.execute(
            "SELECT * FROM tasks WHERE project_id=? ORDER BY created_at", (project_id,)
        ).fetchall()]
        return proj


def list_projects(status: Optional[str] = None) -> list[dict]:
    with _conn() as c:
        if status:
            rows = c.execute("SELECT * FROM projects WHERE status=? ORDER BY updated_at DESC", (status,)).fetchall()
        else:
            rows = c.execute("SELECT * FROM projects ORDER BY updated_at DESC").fetchall()
        return [dict(r) for r in rows]


def set_project_status(project_id: str, status: str, note: str = "") -> Optional[dict]:
    with _conn() as c:
        c.execute("UPDATE projects SET status=?, updated_at=? WHERE id=?", (status, now(), project_id))
    log("project", project_id, "status", f"{status} {note}".strip())
    return get_project(project_id)


def add_task(project_id: str, title: str, due_date: str = "", notes: str = "") -> dict:
    tid = new_id("task")
    t = now()
    with _conn() as c:
        c.execute(
            "INSERT INTO tasks (id, project_id, title, status, due_date, notes, created_at, updated_at) VALUES (?,?,?,?,?,?,?,?)",
            (tid, project_id, title, "Todo", due_date, notes, t, t),
        )
    log("task", tid, "created", title)
    return get_project(project_id)


def set_task_status(task_id: str, status: str) -> None:
    with _conn() as c:
        c.execute("UPDATE tasks SET status=?, updated_at=? WHERE id=?", (status, now(), task_id))
    log("task", task_id, "status", status)


# ---------------------------------------------------------------- leads ----

def create_lead(name: str, source: str = "", contact: str = "", interest: str = "", notes: str = "") -> dict:
    lid = new_id("lead")
    t = now()
    with _conn() as c:
        c.execute(
            """INSERT INTO leads (id, name, source, contact, interest, status, notes, created_at, updated_at)
               VALUES (?,?,?,?,?,?,?,?,?)""",
            (lid, name, source, contact, interest, "New", notes, t, t),
        )
    log("lead", lid, "created", name)
    return get_lead(lid)


def get_lead(lead_id: str) -> Optional[dict]:
    with _conn() as c:
        row = c.execute("SELECT * FROM leads WHERE id=?", (lead_id,)).fetchone()
        return dict(row) if row else None


def list_leads(status: Optional[str] = None) -> list[dict]:
    with _conn() as c:
        if status:
            rows = c.execute("SELECT * FROM leads WHERE status=? ORDER BY updated_at DESC", (status,)).fetchall()
        else:
            rows = c.execute("SELECT * FROM leads ORDER BY updated_at DESC").fetchall()
        return [dict(r) for r in rows]


def set_lead_status(lead_id: str, status: str, itflow_client_id: str = "") -> Optional[dict]:
    with _conn() as c:
        if itflow_client_id:
            c.execute("UPDATE leads SET status=?, itflow_client_id=?, updated_at=? WHERE id=?",
                      (status, itflow_client_id, now(), lead_id))
        else:
            c.execute("UPDATE leads SET status=?, updated_at=? WHERE id=?", (status, now(), lead_id))
    log("lead", lead_id, "status", status)
    return get_lead(lead_id)


def digest() -> dict:
    """One snapshot: what needs attention right now."""
    ideas = list_ideas()
    projects = list_projects()
    leads = list_leads()
    return {
        "ideas_to_review": [i for i in ideas if i["status"] == "New"],
        "top_ideas": [i for i in ideas if i["viability_verdict"] == "Pursue"][:5],
        "active_projects": [p for p in projects if p["status"] == "Active"],
        "stale_projects": [p for p in projects if p["status"] == "Planning"],
        "open_leads": [l for l in leads if l["status"] not in ("Won", "Lost")],
        "counts": {
            "ideas": len(ideas), "projects": len(projects), "leads": len(leads),
        },
    }
