"""MCP server exposing qwerty-ops as tools for an agent (Hermes, Claude
Desktop, Claude Code, etc). Mirrors jobpipe's approach: one tool per
action, thin wrappers over app.models.

In deployment this is mounted inside app.api's FastAPI app at /mcp (see
there), so the agent reaches it at the same host/port as the REST API --
that's what agent-config/mcp-config.example.json's qwerty-ops entry
points at. The run modes below are for stdio use (an agent running on
the same machine) or standalone HTTP (quick local testing without
spinning up the whole REST API):

Run (stdio):   python -m app.mcp_server
Run (http):    python -m app.mcp_server --http   # 0.0.0.0:8901/mcp by
               default (QWERTYOPS_MCP_HOST/QWERTYOPS_MCP_PORT override);
               set QWERTYOPS_API_KEY to require it as an X-API-Key
               header, same as the REST API in app.api -- unset, this
               is unauthenticated, so only run --http this way behind
               something trusted (a tunnel, a VPN, localhost).
"""
from __future__ import annotations

import os
import sys

from mcp.server.fastmcp import FastMCP

from . import chat
from . import finance
from . import models
from . import queue as job_queue
from .auth import RawApiKeyMiddleware

models.init_db()

mcp = FastMCP("qwerty-ops")


@mcp.tool()
def create_idea(
    title: str, description: str = "", target_client_type: str = "",
    est_effort_days: float | None = None, est_cost_kes: float | None = None,
    est_revenue_year1_kes: float | None = None,
    market_signal: int = 5, strategic_fit: int = 5, technical_fit: int = 5,
    notes: str = "",
) -> dict:
    """Record a new business idea and score its viability (0-100).

    market_signal/strategic_fit/technical_fit are 0-10 estimates:
    market_signal = evidence of real demand, strategic_fit = how well it
    grows Qwerty Systems' story, technical_fit = how well it matches the
    stack (Spring Boot, React/Next, Flutter, M-Pesa, AI/MCP work).
    """
    idea = models.Idea(
        title=title, description=description, target_client_type=target_client_type,
        est_effort_days=est_effort_days, est_cost_kes=est_cost_kes,
        est_revenue_year1_kes=est_revenue_year1_kes, market_signal=market_signal,
        strategic_fit=strategic_fit, technical_fit=technical_fit, notes=notes,
    )
    return models.create_idea(idea)


@mcp.tool()
def list_ideas(status: str | None = None) -> list[dict]:
    """List ideas, best viability score first. status: New, Promoted, Park, or omit for all."""
    return models.list_ideas(status)


@mcp.tool()
def get_idea(idea_id: str) -> dict | None:
    """Get one idea's full record, including its viability breakdown."""
    return models.get_idea(idea_id)


@mcp.tool()
def rescore_idea(idea_id: str, **fields) -> dict | None:
    """Update an idea's inputs (any of market_signal, strategic_fit,
    technical_fit, est_effort_days, est_cost_kes, est_revenue_year1_kes)
    and recompute its viability score."""
    return models.rescore_idea(idea_id, **fields)


@mcp.tool()
def set_idea_status(idea_id: str, status: str) -> dict | None:
    """Set an idea's status: New, Reviewing, Park, Promoted."""
    return models.set_idea_status(idea_id, status)


@mcp.tool()
def promote_idea_to_project(idea_id: str, client_name: str = "") -> dict | None:
    """Turn a viable idea into a tracked project."""
    return models.promote_idea_to_project(idea_id, client_name)


@mcp.tool()
def create_project(
    name: str, idea_id: str | None = None, client_name: str = "",
    itflow_client_id: str = "", start_date: str = "", target_date: str = "",
    budget_kes: float | None = None, notes: str = "",
) -> dict:
    """Create a project to track and plan, optionally linked to an idea
    and/or an ITFlow client_id (see the itflow-bridge tools)."""
    return models.create_project(
        name=name, idea_id=idea_id, client_name=client_name,
        itflow_client_id=itflow_client_id, start_date=start_date,
        target_date=target_date, budget_kes=budget_kes, notes=notes,
    )


@mcp.tool()
def list_projects(status: str | None = None) -> list[dict]:
    """List projects. status: Planning, Active, On Hold, Done, or omit for all."""
    return models.list_projects(status)


@mcp.tool()
def get_project(project_id: str) -> dict | None:
    """Get a project with its tasks."""
    return models.get_project(project_id)


@mcp.tool()
def set_project_status(project_id: str, status: str, note: str = "") -> dict | None:
    """Move a project between Planning, Active, On Hold, Done."""
    return models.set_project_status(project_id, status, note)


@mcp.tool()
def add_task(project_id: str, title: str, due_date: str = "", notes: str = "") -> dict | None:
    """Add a task/milestone to a project's plan."""
    return models.add_task(project_id, title, due_date, notes)


@mcp.tool()
def set_task_status(task_id: str, status: str) -> dict:
    """Mark a task Todo, Doing, or Done."""
    models.set_task_status(task_id, status)
    return {"ok": True}


@mcp.tool()
def create_lead(name: str, source: str = "", contact: str = "", interest: str = "", notes: str = "") -> dict:
    """Log a prospective client / lead for Qwerty Systems to pursue."""
    return models.create_lead(name=name, source=source, contact=contact, interest=interest, notes=notes)


@mcp.tool()
def list_leads(status: str | None = None) -> list[dict]:
    """List leads. status: New, Contacted, Qualified, Won, Lost, or omit for all."""
    return models.list_leads(status)


@mcp.tool()
def set_lead_status(lead_id: str, status: str, itflow_client_id: str = "") -> dict | None:
    """Update a lead's status. Pass itflow_client_id once they're created
    as a client in ITFlow, so the lead and the ITFlow record link up."""
    return models.set_lead_status(lead_id, status, itflow_client_id)


@mcp.tool()
def digest() -> dict:
    """One snapshot of what needs attention: ideas to review, top ideas
    to pursue, active/stale projects, open leads, pending approvals."""
    return models.digest()


# -------------------------------------------------------------- finance ----

@mcp.tool()
def import_finance_csv(csv_text: str) -> dict:
    """Import an sms_stat CSV export (the app's own M-Pesa SMS parse
    export — Date,Time,Code,Type,Amount,Fee,BalanceAfter,Counterparty,
    AccountOrPhone,SenderAddress,RawMessage). Safe to re-run with an
    overlapping export; rows are deduplicated by M-Pesa transaction code.
    Returns counts of imported/duplicate/invalid rows."""
    return finance.import_csv(csv_text)


@mcp.tool()
def list_finance_transactions(
    direction: str | None = None, category: str | None = None, limit: int = 500,
) -> list[dict]:
    """List imported M-Pesa transactions. direction: 'in', 'out', 'other',
    or omit for all. category: a business category like 'Paybill',
    'P2P In', 'Airtime', or omit for all."""
    return finance.list_transactions(direction=direction, category=category, limit=limit)


@mcp.tool()
def set_finance_category(txn_id: str, category: str) -> dict | None:
    """Recategorize one transaction (overrides the category it was
    auto-assigned from its M-Pesa transaction type on import)."""
    return finance.set_transaction_category(txn_id, category)


@mcp.tool()
def finance_summary(months: int = 6) -> dict:
    """Monthly in/out/net/fees for the last `months` months, plus an
    all-time category breakdown and totals — the Finance screen's numbers."""
    return finance.summary(months)


# ----------------------------------------------------------------- chat ----
#
# This agent (you) IS the agent the design spec describes — these tools
# are for the *other*, lightweight chat surface qwerty-ops exposes in the
# browser for when nobody's at an MCP-connected agent: it answers from a
# home Ollama model via the job queue, not from you. Use these only if
# asked to manage or inspect that chat surface itself (e.g. "what did the
# web chat say earlier"), not as your own way of answering questions —
# call the other tools here directly for that.

@mcp.tool()
def send_chat_message(message: str, conversation_id: str | None = None) -> dict:
    """Send a message to the browser chat surface (answered by the home
    Ollama model over the job queue, not by you). Omit conversation_id to
    start a new conversation. Returns immediately with a 'pending' reply;
    call get_chat_conversation to check whether it's resolved yet."""
    return chat.send_message(conversation_id, message)


@mcp.tool()
def list_chat_conversations() -> list[dict]:
    """List the browser chat surface's conversations, most recent first."""
    return chat.list_conversations()


@mcp.tool()
def get_chat_conversation(conversation_id: str) -> dict | None:
    """Get one chat conversation with all its messages. Resolves any
    pending assistant replies against the job queue as it reads."""
    return chat.get_conversation(conversation_id)


# ------------------------------------------------------------ approvals ----

@mcp.tool()
def request_approval(
    kind: str, summary: str, diff: str, apply_fn: str,
    apply_args: dict | None = None, entity: str = "", entity_id: str = "",
    expires_in_days: float = 7,
) -> dict:
    """Propose a write for a human to approve instead of applying it now —
    use this for anything consequential (promoting an idea, closing a
    lead as Won/Lost, moving a project's status) rather than calling the
    direct tool. apply_fn must be one of the registered actions:
    set_idea_status, promote_idea_to_project, set_project_status,
    set_lead_status. apply_args are the exact kwargs that action needs
    (e.g. {"idea_id": "idea_abc123", "status": "Promoted"}). summary is a
    one-line human-readable description; diff is a short before/after (or
    plain description of the change) for the approvals screen. The
    request sits as 'pending' until approved, rejected, or it expires
    after expires_in_days (default 7) with no decision."""
    return models.request_approval(
        kind=kind, summary=summary, diff=diff, apply_fn=apply_fn,
        apply_args=apply_args, entity=entity, entity_id=entity_id,
        expires_in_days=expires_in_days,
    )


@mcp.tool()
def list_approvals(status: str | None = None) -> list[dict]:
    """List approval requests. status: pending, applied, rejected,
    expired, failed, or omit for all. Expired pending ones are marked
    expired automatically whenever this is called."""
    return models.list_approvals(status)


@mcp.tool()
def get_approval(approval_id: str) -> dict | None:
    """Get one approval request's full record, including its apply_args."""
    return models.get_approval(approval_id)


@mcp.tool()
def decide_approval(approval_id: str, decision: str, note: str = "") -> dict | None:
    """Approve or reject a pending approval request. decision: 'approve'
    (actually runs its registered action and records whether that
    succeeded) or 'reject' (closes it out, nothing is applied). Has no
    effect on a request that's already been decided or has expired."""
    return models.decide_approval(approval_id, decision, note)


@mcp.tool()
def push_home_job(kind: str, args: dict | None = None) -> dict:
    """Queue work for the home-PC worker — e.g. kind='ollama_chat' with
    args={'messages': [...]} to run a local-model chat. Returns the job
    record; use get_home_job_result(job_id) to poll for the outcome."""
    return job_queue.push_job(kind, args or {})


@mcp.tool()
def get_home_job_result(job_id: str) -> dict | None:
    """Poll a home-PC job's result. Returns None while still pending."""
    return job_queue.get_result(job_id)


if __name__ == "__main__":
    if "--http" in sys.argv:
        import uvicorn

        host = os.environ.get("QWERTYOPS_MCP_HOST", "0.0.0.0")
        port = int(os.environ.get("QWERTYOPS_MCP_PORT", "8901"))
        api_key = os.environ.get("QWERTYOPS_API_KEY", "")
        if not api_key:
            print(
                "WARNING: QWERTYOPS_API_KEY is not set -- the MCP HTTP endpoint "
                "is unauthenticated. Set it, or only expose this behind something "
                "trusted (a tunnel, a VPN, localhost).",
                file=sys.stderr,
            )
        app = RawApiKeyMiddleware(mcp.streamable_http_app(), api_key=api_key)
        uvicorn.run(app, host=host, port=port, log_level=mcp.settings.log_level.lower())
    else:
        mcp.run()
