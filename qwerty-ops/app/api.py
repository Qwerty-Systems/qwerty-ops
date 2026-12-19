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

from contextlib import asynccontextmanager
from pathlib import Path
from typing import Optional

from fastapi import FastAPI, HTTPException, Request
from fastapi.responses import HTMLResponse, JSONResponse, PlainTextResponse
from fastapi.templating import Jinja2Templates
from pydantic import BaseModel

from . import chat
from . import finance
from . import mcp_server as agent_tools
from . import models
from . import queue as job_queue
from .auth import ApiKeyMiddleware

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
def api_finance_set_category(txn_id: str, category: str):
    txn = finance.set_transaction_category(txn_id, category)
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
    # Starlette's TemplateResponse takes `request` as its first positional
    # argument (name, then context) -- calling it the old way, with
    # context (including "request") passed where `name` belongs, silently
    # makes `name` a dict instead of a string, which breaks Jinja2's
    # template cache with a cryptic "unhashable type: 'dict'" deep inside
    # jinja2/utils.py. This was previously (and wrongly) written off as a
    # sandbox-only quirk; it reproduces identically in a real deployment.
    return templates.TemplateResponse(request, "dashboard.html", {"d": d})
