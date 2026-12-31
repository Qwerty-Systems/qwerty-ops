"""FastAPI app: REST API + a small server-rendered dashboard for
qwerty-ops, with the MCP server (app.mcp_server) mounted at /mcp so the
agent reaches both over the same host/port -- matching the single URL
agent-config/mcp-config.example.json already points at
(https://ops.qwerty.co.ke/mcp, reverse-proxied to this process).

Run: uvicorn app.api:app --host 127.0.0.1 --port 8900

Set QWERTYOPS_API_KEY to require it as an X-API-Key header on every
route except /health (covers the REST API and /mcp alike, since both
live behind the same middleware in one process now). See app/auth.py.
"""
from __future__ import annotations

import ast
import os
from contextlib import asynccontextmanager
from datetime import datetime
from pathlib import Path
from typing import Optional

from fastapi import FastAPI, Form, HTTPException, Request, Response
from fastapi.responses import HTMLResponse, JSONResponse, PlainTextResponse, RedirectResponse
from fastapi.templating import Jinja2Templates
from pydantic import BaseModel

from . import chat
from . import finance
from . import idea_pdf
from . import itflow_client
from . import jobpipe_client
from . import kinectsuite_client
from . import mcp_server as agent_tools
from . import models
from . import queue as job_queue
from .auth import COOKIE_NAME, ApiKeyMiddleware

models.init_db()

# FastMCP's own streamable_http_path defaults to "/mcp" already, which
# is exactly where we want it. We add its route directly to this app's
# router rather than app.mount("/mcp", ...): a Mount only matches "/mcp/"
# and 307-redirects a request for the bare "/mcp" agent-config.json
# actually points at -- harmless with curl -L, but a redirect whose
# Location header depends on this process seeing the real external
# scheme/host (via X-Forwarded-* from the reverse proxy) is one more way
# for that to come out wrong. Adding the route directly matches "/mcp"
# exactly, no redirect involved.
agent_tools.mcp.settings.streamable_http_path = "/mcp"
_mcp_asgi_app = agent_tools.mcp.streamable_http_app()


@asynccontextmanager
async def _lifespan(app: FastAPI):
    # Nothing mounts/includes this sub-app's own lifespan (only the
    # top-level app's is invoked by the ASGI server) -- so its session
    # manager has to be started explicitly here instead.
    async with agent_tools.mcp.session_manager.run():
        yield


app = FastAPI(title="qwerty-ops", version="0.1.0", lifespan=_lifespan)
app.add_middleware(ApiKeyMiddleware)
for _route in _mcp_asgi_app.routes:
    app.router.routes.append(_route)
templates = Jinja2Templates(directory=str(Path(__file__).parent / "templates"))


def _qo_date(value) -> str:
    """Jinja filter: epoch seconds (how every timestamp in this app is
    stored) -> a short human date, for the dashboard/approvals/finance
    screens. Blank for anything unset rather than raising."""
    if not value:
        return "—"
    try:
        return datetime.fromtimestamp(float(value)).strftime("%d %b, %H:%M")
    except (TypeError, ValueError, OSError):
        return "—"


templates.env.filters["qo_date"] = _qo_date


def _ctx(request: Request, active: str, **extra) -> dict:
    """Context every page template needs regardless of what it's actually
    showing -- which nav item is active, and the approvals badge count
    base.html's nav rail and topbar both render."""
    ctx = {
        "request": request,
        "active": active,
        "pending_approvals": len(models.list_approvals("pending")),
        "owner_name": os.environ.get("QWERTYOPS_OWNER_NAME", "ROKU"),
    }
    ctx.update(extra)
    return ctx


def _idea_breakdown(idea: dict) -> list[tuple[str, float]]:
    """idea['viability_breakdown'] is a Python dict repr (str(dict), see
    models.create_idea) rather than JSON -- ast.literal_eval is the safe
    way to read a literal back, same idea as json.loads but for repr()."""
    raw = idea.get("viability_breakdown")
    if not raw:
        return []
    try:
        parts = ast.literal_eval(raw)
    except (ValueError, SyntaxError):
        return []
    labels = {
        "market_signal": "Market signal", "strategic_fit": "Strategic fit",
        "technical_fit": "Technical fit", "roi": "ROI", "effort_inverse": "Effort (inverse)",
    }
    return [(labels.get(k, k), v) for k, v in parts.items()]


# -------------------------------------------------------------- login -----

@app.get("/login", response_class=HTMLResponse)
def login_form(request: Request, next: str = "/", error: str = ""):
    return templates.TemplateResponse(request, "login.html", {"next": next, "error": error})


@app.post("/login")
def login_submit(request: Request, key: str = Form(...), next: str = Form("/")):
    configured = os.environ.get("QWERTYOPS_API_KEY", "")
    if not configured or key != configured:
        return RedirectResponse(
            f"/login?next={next}&error=Incorrect+key", status_code=303,
        )
    response = RedirectResponse(next or "/", status_code=303)
    # HttpOnly: this cookie never needs to be read by page JS -- the
    # browser attaches it automatically on every same-origin request
    # (including the UI's own fetch() calls), and keeping it out of the
    # DOM/JS reach is strictly safer. Not Secure-flagged here since this
    # app doesn't assume it's always served over TLS (e.g. local dev),
    # but it should be in any reverse-proxied cloud deployment -- see
    # README for the recommended Caddy/nginx config.
    response.set_cookie(COOKIE_NAME, configured, httponly=True, samesite="lax", max_age=60 * 60 * 24 * 30)
    return response


@app.post("/logout")
def logout():
    response = RedirectResponse("/login", status_code=303)
    response.delete_cookie(COOKIE_NAME)
    return response


# ------------------------------------------------------------- schemas -----

class IdeaIn(BaseModel):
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


class ProjectIn(BaseModel):
    name: str
    idea_id: Optional[str] = None
    client_name: str = ""
    itflow_client_id: str = ""
    start_date: str = ""
    target_date: str = ""
    budget_kes: Optional[float] = None
    notes: str = ""


class TaskIn(BaseModel):
    title: str
    due_date: str = ""
    notes: str = ""


class LeadIn(BaseModel):
    name: str
    source: str = ""
    contact: str = ""
    interest: str = ""
    notes: str = ""


class StatusIn(BaseModel):
    status: str
    note: str = ""


class NoteIn(BaseModel):
    title: str
    body: str = ""


class CategoryIn(BaseModel):
    category: str


class TimeEntryIn(BaseModel):
    minutes: float
    note: str = ""


class JobIn(BaseModel):
    kind: str
    args: dict = {}


class ApprovalIn(BaseModel):
    kind: str
    summary: str
    diff: str
    apply_fn: str
    apply_args: dict = {}
    entity: str = ""
    entity_id: str = ""
    expires_in_days: float = 7


class DecisionIn(BaseModel):
    decision: str  # "approve" | "reject"
    note: str = ""


class ChatIn(BaseModel):
    message: str
    conversation_id: Optional[str] = None
    ollama_model: Optional[str] = None


# --------------------------------------------------------------- ideas -----

@app.post("/ideas")
def api_create_idea(idea: IdeaIn):
    return models.create_idea(models.Idea(**idea.model_dump()))


@app.get("/ideas")
def api_list_ideas(status: Optional[str] = None):
    return models.list_ideas(status)


@app.get("/ideas/{idea_id}")
def api_get_idea(idea_id: str):
    idea = models.get_idea(idea_id)
    if not idea:
        raise HTTPException(404, "idea not found")
    return idea


@app.post("/ideas/{idea_id}/rescore")
def api_rescore_idea(idea_id: str, fields: dict):
    idea = models.rescore_idea(idea_id, **fields)
    if not idea:
        raise HTTPException(404, "idea not found")
    return idea


@app.post("/ideas/{idea_id}/status")
def api_idea_status(idea_id: str, body: StatusIn):
    idea = models.set_idea_status(idea_id, body.status)
    if not idea:
        raise HTTPException(404, "idea not found")
    return idea


@app.post("/ideas/{idea_id}/promote")
def api_promote_idea(idea_id: str, client_name: str = ""):
    """Turn a 'Pursue' idea into a project in one step."""
    project = models.promote_idea_to_project(idea_id, client_name)
    if not project:
        raise HTTPException(404, "idea not found")
    return project


@app.get("/ideas/{idea_id}/export.pdf")
def api_export_idea_pdf(idea_id: str):
    """IdeaDetail.dc.html's "Export one-pager (PDF)" button -- built only
    from the idea's own real fields and the same viability breakdown the
    live page shows, nothing invented."""
    idea = models.get_idea(idea_id)
    if not idea:
        raise HTTPException(404, "idea not found")
    pdf_bytes = idea_pdf.build_one_pager(idea, _idea_breakdown(idea))
    # ASCII only -- Content-Disposition's filename is a latin-1 header in
    # Starlette (RFC 6266's filename* extension for non-ASCII names isn't
    # used here), so anything outside ASCII (isalnum() alone still passes
    # e.g. CJK text through, since those are "alphanumeric" to Python)
    # would otherwise crash the response outright.
    safe_title = "".join(c for c in idea["title"] if c.isascii() and (c.isalnum() or c in " -_")).strip()[:60] or "idea"
    return Response(
        pdf_bytes, media_type="application/pdf",
        headers={"Content-Disposition": f'attachment; filename="{safe_title}.pdf"'},
    )


# ------------------------------------------------------------ projects -----

@app.post("/projects")
def api_create_project(project: ProjectIn):
    return models.create_project(**project.model_dump())


@app.get("/projects")
def api_list_projects(status: Optional[str] = None):
    return models.list_projects(status)


@app.get("/projects/{project_id}")
def api_get_project(project_id: str):
    project = models.get_project(project_id)
    if not project:
        raise HTTPException(404, "project not found")
    return project


@app.post("/projects/{project_id}/status")
def api_project_status(project_id: str, body: StatusIn):
    project = models.set_project_status(project_id, body.status, body.note)
    if not project:
        raise HTTPException(404, "project not found")
    return project


@app.post("/projects/{project_id}/tasks")
def api_add_task(project_id: str, task: TaskIn):
    if not models.get_project(project_id):
        raise HTTPException(404, "project not found")
    return models.add_task(project_id, task.title, task.due_date, task.notes)


@app.post("/tasks/{task_id}/status")
def api_task_status(task_id: str, body: StatusIn):
    models.set_task_status(task_id, body.status)
    return {"ok": True}


@app.post("/tasks/{task_id}/time")
def api_log_time(task_id: str, body: TimeEntryIn):
    if not models.get_task(task_id):
        raise HTTPException(404, "task not found")
    return models.log_time(task_id, body.minutes, body.note)


@app.get("/tasks/{task_id}/time")
def api_list_time(task_id: str):
    if not models.get_task(task_id):
        raise HTTPException(404, "task not found")
    return models.list_time_entries(task_id)


# ---------------------------------------------------------------- notes ----

@app.post("/notes")
def api_create_note(note: NoteIn):
    return models.create_note(note.title, note.body)


@app.get("/notes")
def api_list_notes():
    return models.list_notes()


# ---------------------------------------------------------------- leads ----

@app.post("/leads")
def api_create_lead(lead: LeadIn):
    return models.create_lead(**lead.model_dump())


@app.get("/leads")
def api_list_leads(status: Optional[str] = None):
    return models.list_leads(status)


@app.post("/leads/{lead_id}/status")
def api_lead_status(lead_id: str, body: StatusIn, itflow_client_id: str = ""):
    lead = models.set_lead_status(lead_id, body.status, itflow_client_id)
    if not lead:
        raise HTTPException(404, "lead not found")
    return lead


# --------------------------------------------------------------- finance ----

@app.post("/finance/import")
async def api_finance_import(request: Request):
    """Import an sms_stat CSV export. Send the raw CSV as the request body
    (Content-Type: text/csv or anything else — it's read as text, not
    parsed as JSON). Safe to re-run with an overlapping export; rows are
    deduplicated by M-Pesa transaction code."""
    body = (await request.body()).decode("utf-8")
    try:
        return finance.import_csv(body)
    except ValueError as exc:
        raise HTTPException(400, str(exc))


@app.get("/finance/transactions")
def api_finance_transactions(
    direction: Optional[str] = None, category: Optional[str] = None,
    since: Optional[float] = None, until: Optional[float] = None, limit: int = 500,
):
    return finance.list_transactions(direction, category, since, until, limit)


@app.get("/finance/transactions/{txn_id}")
def api_finance_get_transaction(txn_id: str):
    txn = finance.get_transaction(txn_id)
    if not txn:
        raise HTTPException(404, "transaction not found")
    return txn


@app.post("/finance/transactions/{txn_id}/category")
def api_finance_set_category(txn_id: str, body: CategoryIn):
    txn = finance.set_transaction_category(txn_id, body.category)
    if not txn:
        raise HTTPException(404, "transaction not found")
    return txn


@app.get("/finance/summary")
def api_finance_summary(months: int = 6):
    """Monthly in/out/net/fees + an all-time category breakdown — what the
    Finance screen's stat cards and bars need."""
    return finance.summary(months)


@app.get("/finance/export.csv")
def api_finance_export(direction: Optional[str] = None, category: Optional[str] = None):
    csv_text = finance.export_csv(direction, category)
    return PlainTextResponse(
        csv_text, media_type="text/csv",
        headers={"Content-Disposition": "attachment; filename=qwerty-ops-finance-export.csv"},
    )


# ----------------------------------------------------------- approvals ----

@app.post("/approvals")
def api_request_approval(body: ApprovalIn):
    try:
        return models.request_approval(**body.model_dump())
    except ValueError as exc:
        raise HTTPException(400, str(exc))


@app.get("/approvals")
def api_list_approvals(status: Optional[str] = None):
    return models.list_approvals(status)


@app.get("/approvals/{approval_id}")
def api_get_approval(approval_id: str):
    approval = models.get_approval(approval_id)
    if not approval:
        raise HTTPException(404, "approval not found")
    return approval


@app.post("/approvals/{approval_id}/decide")
def api_decide_approval(approval_id: str, body: DecisionIn):
    try:
        approval = models.decide_approval(approval_id, body.decision, body.note)
    except ValueError as exc:
        raise HTTPException(400, str(exc))
    if not approval:
        raise HTTPException(404, "approval not found")
    return approval


# ------------------------------------------------------------------ chat ----

@app.post("/chat")
def api_chat_send(body: ChatIn):
    """Send a message. Omit conversation_id to start a new conversation.
    The reply comes back 'pending' — poll GET /chat/{conversation_id}
    (it resolves against the job queue on every read) until the
    assistant message's status is 'complete' (or 'error' if the home
    worker couldn't answer)."""
    try:
        return chat.send_message(body.conversation_id, body.message, body.ollama_model)
    except ValueError as exc:
        raise HTTPException(404, str(exc))


@app.get("/chat")
def api_chat_list():
    return chat.list_conversations()


@app.get("/chat/{conversation_id}")
def api_chat_get(conversation_id: str):
    conv = chat.get_conversation(conversation_id)
    if not conv:
        raise HTTPException(404, "conversation not found")
    return conv


# ---------------------------------------------------------- home jobs -----

@app.post("/jobs")
def api_push_job(job: JobIn):
    """Queue a job for the home-PC worker (Ollama calls, KinectSuite, etc).
    Poll /jobs/{id}/result for the outcome."""
    return job_queue.push_job(job.kind, job.args)


@app.get("/jobs/{job_id}/result")
def api_job_result(job_id: str):
    result = job_queue.get_result(job_id)
    if result is None:
        return JSONResponse(status_code=202, content={"status": "pending"})
    return result


# -------------------------------------------------------------- digest -----

@app.get("/digest")
def api_digest():
    return models.digest()


# -------------------------------------------------------------- health -----

@app.get("/health")
def health():
    return {"ok": True}


# ----------------------------------------------------------- dashboard -----

@app.get("/", response_class=HTMLResponse)
def dashboard(request: Request):
    d = models.digest()
    try:
        finance_summary = finance.summary(1)
    except Exception:
        finance_summary = None
    worker_ok = True
    try:
        job_queue.queue_depth()
    except Exception:
        worker_ok = False
    # digest()'s active_projects come from list_projects(), which has no
    # task data -- the design's "Active projects" card shows a real
    # percent-complete bar per project (design/screens/Main.dc.html), so
    # fetch each one's tasks here rather than inventing a number.
    active_projects_with_progress = []
    for p in d["active_projects"][:4]:
        full = models.get_project(p["id"])
        total = len(full["tasks"])
        done = len([t for t in full["tasks"] if t["status"] == "Done"])
        active_projects_with_progress.append({**p, "pct": round(done / total * 100) if total else 0})
    # The design's dashboard has one leads panel, "Leads to chase · stale
    # 7d+" (design/screens/Main.dc.html), not a plain open-leads list --
    # leads.updated_at is real (bumped on every status change), so this is
    # a genuine staleness filter, not invented data.
    now_ts = datetime.now().timestamp()
    stale_leads = sorted(
        (
            {**l, "days_stale": int((now_ts - l["updated_at"]) // 86400)}
            for l in d["open_leads"]
            if (now_ts - l["updated_at"]) >= 7 * 86400
        ),
        key=lambda l: l["days_stale"],
        reverse=True,
    )
    # Starlette's TemplateResponse takes `request` as its first positional
    # argument (name, then context) -- calling it the old way, with
    # context (including "request") passed where `name` belongs, silently
    # makes `name` a dict instead of a string, which breaks Jinja2's
    # template cache with a cryptic "unhashable type: 'dict'" deep inside
    # jinja2/utils.py. This was previously (and wrongly) written off as a
    # sandbox-only quirk; it reproduces identically in a real deployment.
    return templates.TemplateResponse(
        request, "dashboard.html",
        _ctx(
            request, "today", d=d, finance_summary=finance_summary,
            worker_ok=worker_ok, active_projects_with_progress=active_projects_with_progress,
            stale_leads=stale_leads,
        ),
    )


# ------------------------------------------------------------- web UI -----
#
# Real, server-rendered screens matching the design canvas (design/ in this
# repo's root), wired to the same data the REST API above serves -- these
# live under /ui/ precisely so they don't collide with the JSON routes a
# path like GET /ideas already means for the agent/MCP side. Actions on
# these pages (approve, promote, change status, send a chat message) are
# small fetch() calls straight at the existing REST endpoints, so there's
# exactly one place that owns each piece of business logic.

@app.get("/ui/ideas", response_class=HTMLResponse)
def ui_ideas(request: Request, status: Optional[str] = None):
    all_ideas = models.list_ideas()
    statuses = sorted({i["status"] for i in all_ideas if i["status"]})
    ideas = [i for i in all_ideas if not status or i["status"] == status]
    return templates.TemplateResponse(
        request, "ideas.html",
        _ctx(request, "ideas", ideas=ideas, statuses=statuses, status=status),
    )


@app.get("/ui/ideas/{idea_id}", response_class=HTMLResponse)
def ui_idea_detail(request: Request, idea_id: str):
    idea = models.get_idea(idea_id)
    if not idea:
        raise HTTPException(404, "idea not found")
    return templates.TemplateResponse(
        request, "idea_detail.html",
        _ctx(request, "ideas", idea=idea, breakdown=_idea_breakdown(idea)),
    )


@app.get("/ui/projects", response_class=HTMLResponse)
def ui_projects(request: Request):
    projects = [models.get_project(p["id"]) for p in models.list_projects()]
    return templates.TemplateResponse(
        request, "projects.html", _ctx(request, "projects", projects=projects),
    )


@app.get("/ui/projects/{project_id}", response_class=HTMLResponse)
def ui_project_detail(request: Request, project_id: str):
    project = models.get_project(project_id)
    if not project:
        raise HTTPException(404, "project not found")
    return templates.TemplateResponse(
        request, "project_detail.html", _ctx(request, "projects", project=project),
    )


# Canonical pipeline stages, in the order the kanban board shows them. A
# lead whose status isn't one of these (set by hand, or by an older build)
# still shows up -- in its own trailing column named after that status --
# rather than silently vanishing from the board.
_PIPELINE_STAGES = ["New", "Contacted", "In discussion", "Won", "Lost"]


@app.get("/ui/pipeline", response_class=HTMLResponse)
def ui_pipeline(request: Request):
    leads = models.list_leads()
    stages = list(_PIPELINE_STAGES)
    for l in leads:
        if l["status"] not in stages:
            stages.append(l["status"])
    columns = [(s, [l for l in leads if l["status"] == s]) for s in stages]
    columns = [(s, ls) for s, ls in columns if ls or s in _PIPELINE_STAGES]
    return templates.TemplateResponse(
        request, "pipeline.html",
        _ctx(request, "pipeline", columns=columns, all_stages=stages),
    )


@app.get("/ui/clients", response_class=HTMLResponse)
def ui_clients(request: Request):
    won = models.list_leads("Won")
    if itflow_client.is_configured():
        try:
            clients = itflow_client.list_clients()
        except itflow_client.ITFlowUnavailable as exc:
            return templates.TemplateResponse(
                request, "external_stub.html",
                _ctx(
                    request, "clients", page_title="Clients",
                    blurb=f"ITFLOW_BASE_URL/ITFLOW_API_KEY are set, but the request to ITFlow failed: {exc}. "
                          "Shown below instead: leads this pipeline has marked Won.",
                    items=[{"name": l["name"], "detail": l.get("itflow_client_id") or "no ITFlow client id yet"} for l in won],
                    link="/ui/pipeline", link_label="Open pipeline",
                ),
            )
        won_by_itflow_id = {l["itflow_client_id"]: l for l in won if l.get("itflow_client_id")}
        return templates.TemplateResponse(
            request, "clients.html",
            _ctx(request, "clients", clients=clients, won_by_itflow_id=won_by_itflow_id),
        )
    # Not configured -- a normal, expected state until ITFLOW_BASE_URL and
    # ITFLOW_API_KEY are set in .env. The closest real data this screen
    # can show without them is leads this pipeline has already marked
    # Won, which is this app's own stand-in for "became a client."
    return templates.TemplateResponse(
        request, "external_stub.html",
        _ctx(
            request, "clients",
            page_title="Clients",
            blurb=(
                "ITFLOW_BASE_URL / ITFLOW_API_KEY aren't set, so this screen can't read "
                "real client records from ITFlow yet -- set both in .env and redeploy to "
                "turn this on. Shown below meanwhile: leads this pipeline has already "
                "marked Won, which is this app's own stand-in for \"became a client.\""
            ),
            items=[{"name": l["name"], "detail": l.get("itflow_client_id") or "no ITFlow client id yet"} for l in won],
            link="/ui/pipeline", link_label="Open pipeline",
        ),
    )


@app.get("/ui/capture", response_class=HTMLResponse)
def ui_capture(request: Request):
    return templates.TemplateResponse(request, "capture.html", _ctx(request, "capture"))


@app.get("/ui/notes", response_class=HTMLResponse)
def ui_notes(request: Request):
    return templates.TemplateResponse(
        request, "notes.html", _ctx(request, "capture", notes=models.list_notes()),
    )


@app.get("/ui/career", response_class=HTMLResponse)
def ui_career(request: Request):
    if not jobpipe_client.is_configured():
        return templates.TemplateResponse(
            request, "external_stub.html",
            _ctx(
                request, "career",
                page_title="Career",
                blurb=(
                    "JOBPIPE_HOME isn't set, so there's no jobpipe data directory to "
                    "read. jobpipe (job-pipeline-tool) is vendored into this image and "
                    "runs for real via its own CLI/cron -- point JOBPIPE_HOME at the "
                    "data directory it writes to (a volume shared with wherever "
                    "`jobpipe daily`/`jobpipe weekly` actually run) and this screen "
                    "will read its real status report."
                ),
            ),
        )
    try:
        report = jobpipe_client.status_report()
        apps = jobpipe_client.list_applications()
    except jobpipe_client.JobPipeUnavailable as exc:
        return templates.TemplateResponse(
            request, "external_stub.html",
            _ctx(
                request, "career",
                page_title="Career",
                blurb=f"JOBPIPE_HOME is set, but jobpipe's data couldn't be read: {exc}",
            ),
        )
    apps_sorted = sorted(apps, key=lambda a: -(a.get("fitScore") or 0))
    counts = report["pipeline"]
    stats = {
        "scored": report["total"],
        "applied": counts.get("Applied", 0) + counts.get("Screening", 0),
        "interviewing": counts.get("Interview", 0),
        "offer": counts.get("Offer", 0),
    }
    return templates.TemplateResponse(
        request, "career.html",
        _ctx(
            request, "career",
            stats=stats, apps=apps_sorted[:20],
            needs_decision=report["needs_decision"],
        ),
    )


# Reference-only roster from vendor/KinectSuite/docs/AGENT.md. KinectSuite's
# local API has no endpoint reporting individual agent state, so this is
# shown as documentation, not live status -- see kinectsuite_client.py.
KINECTSUITE_AGENT_ROSTER = [
    {"name": "Kin", "role": "Orchestrator"},
    {"name": "Hands", "role": "Gesture / Windows / Chrome control"},
    {"name": "Eyes", "role": "Vision / tracking"},
    {"name": "Ledger", "role": "Scores, XP, fitness (read-only SQL)"},
    {"name": "Builder", "role": "Sandboxed file read/write"},
    {"name": "Pulse", "role": "Scheduled health checks"},
]


@app.get("/ui/lab", response_class=HTMLResponse)
def ui_lab(request: Request):
    if not kinectsuite_client.is_configured():
        return templates.TemplateResponse(
            request, "external_stub.html",
            _ctx(
                request, "lab",
                page_title="Lab",
                blurb=(
                    "KINECTSUITE_API_URL isn't set, so there's nothing to read. "
                    "KinectSuite (vendored in full under vendor/KinectSuite) runs "
                    "its local HTTP API on the home PC -- set KINECTSUITE_API_URL "
                    "to that machine's address (e.g. http://192.168.1.x:8787) and "
                    "this screen will show its real sensor/event-bus status. That "
                    "API is unauthenticated and LAN-only by design (see "
                    "vendor/KinectSuite/docs/INTEGRATIONS.md), so this only works "
                    "when qwerty-ops can actually reach the home network -- a "
                    "local docker-compose.local.yml run, or a tunnel, not the "
                    "open internet."
                ),
            ),
        )
    try:
        sensor_status = kinectsuite_client.status()
    except kinectsuite_client.KinectSuiteUnavailable as exc:
        return templates.TemplateResponse(
            request, "external_stub.html",
            _ctx(
                request, "lab",
                page_title="Lab",
                blurb=(
                    f"KINECTSUITE_API_URL is set, but the request to it failed: "
                    f"{exc}. The home PC may be off, KinectSuite may not be "
                    f"running, or this app may not be on the same network -- "
                    f"the API is LAN-only by design, not reachable over the "
                    f"open internet."
                ),
            ),
        )
    return templates.TemplateResponse(
        request, "lab.html",
        _ctx(
            request, "lab",
            sensor_status=sensor_status,
            agents=KINECTSUITE_AGENT_ROSTER,
        ),
    )


@app.get("/ui/finance", response_class=HTMLResponse)
def ui_finance(request: Request):
    return templates.TemplateResponse(
        request, "finance.html",
        _ctx(
            request, "finance",
            summary=finance.summary(),
            transactions=finance.list_transactions(limit=25),
            categories=finance.CATEGORIES,
        ),
    )


@app.get("/ui/approvals", response_class=HTMLResponse)
def ui_approvals(request: Request):
    approvals = models.list_approvals()
    return templates.TemplateResponse(
        request, "approvals.html", _ctx(request, "approvals", approvals=approvals),
    )


@app.get("/ui/agent", response_class=HTMLResponse)
def ui_agent(request: Request, conversation_id: Optional[str] = None):
    conversation = chat.get_conversation(conversation_id) if conversation_id else None
    return templates.TemplateResponse(
        request, "agent.html",
        _ctx(
            request, "agent",
            conversations=chat.list_conversations(),
            conversation=conversation,
        ),
    )


@app.get("/ui/settings", response_class=HTMLResponse)
def ui_settings(request: Request):
    queue_ok = True
    try:
        job_queue.queue_depth()
    except Exception:
        queue_ok = False
    return templates.TemplateResponse(
        request, "settings.html",
        _ctx(
            request, "settings",
            api_key_set=bool(os.environ.get("QWERTYOPS_API_KEY")),
            db_is_postgres=os.environ.get("DATABASE_URL", "").startswith("postgresql"),
            queue_ok=queue_ok,
        ),
    )
