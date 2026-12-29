"""The tool surface for AI agents: one registry served over MCP, exportable as
OpenAI/Anthropic function schemas, and callable from the CLI (`jobpipe tool ...`).

Every tool returns JSON-serialisable data. Tools marked `outward` never act
outward themselves; they only report what the candidate must do.
"""

from __future__ import annotations

import inspect
import json
import re
import typing
from typing import Any, Callable

from .api import ApprovalRequired, JobPipe

_JP: JobPipe | None = None
REGISTRY: dict[str, Callable[..., Any]] = {}
READ_ONLY: set[str] = set()


def pipe() -> JobPipe:
    global _JP
    if _JP is None:
        _JP = JobPipe()
    return _JP


def set_pipe(jp: JobPipe) -> None:
    global _JP
    _JP = jp


def tool(read_only: bool = False):
    def wrap(fn):
        REGISTRY[fn.__name__] = fn
        if read_only:
            READ_ONLY.add(fn.__name__)
        return fn
    return wrap


# ---------------------------------------------------------------- profile
@tool(read_only=True)
def get_profile() -> dict:
    """Return the candidate profile (source of truth for every claim) and which facts are still unknown."""
    return {"profile": pipe().profile, "missing_facts": pipe().missing_facts()}


@tool()
def set_fact(key: str, value: str) -> dict:
    """Record a fact only the candidate can supply, exactly as they stated it. Never call this with a guess.

    Args:
        key: One of salary_expectation, current_salary, notice_period, work_authorisation, relocation,
            availability, references, ai_tools, llm_features, incident_story, design_story, metrics,
            hourly_rate, gender_or_demographics.
        value: The candidate's own words.
    """
    return pipe().set_fact(key, value)


# ------------------------------------------------------------ applications
@tool(read_only=True)
def list_applications(status: str = "", approval: str = "", query: str = "", min_fit: int = 0) -> list:
    """List tracked roles, best fit first.

    Args:
        status: Comma-separated statuses to keep (Saved, Ready, Applied, Screening, Interview, Offer,
            Rejected, Skipped, Withdrawn, Ghosted). Empty for all.
        approval: Filter by approval: pending, approved, rejected. Empty for any.
        query: Free-text filter over every field.
        min_fit: Minimum fit score (0-100).
    """
    return pipe().list_applications(status or None, approval or None, query or None, min_fit or None)


@tool(read_only=True)
def get_application(app_id: str) -> dict:
    """Full record for one role: listing, requirements, fit, drafts, form answers, follow-ups.

    Args:
        app_id: The application id, e.g. "toggl-senior-full-stack".
    """
    return pipe().get_application(app_id)


@tool()
def add_application(role: str, company: str, link: str = "", source: str = "", location: str = "",
                    salary: str = "", deadline: str = "", listing: str = "", notes: str = "") -> dict:
    """Track a new role (status Saved). Refuses duplicates by link or company+role and returns the existing id.

    Args:
        role: Job title.
        company: Employer name.
        link: Listing or application URL.
        source: Where it was found (board name, referral...).
        location: Location or remote constraints as stated.
        salary: Salary as stated in the listing.
        deadline: Closing date YYYY-MM-DD, if stated.
        listing: The listing text (paste it; it powers scoring and tailoring).
        notes: Anything else.
    """
    jp = pipe()
    res = jp.add_application(role, company, link=link, source=source, location=location, salary=salary,
                             deadline=deadline, listing=listing, notes=notes)
    if res.get("created") and listing:
        res["analysis"] = jp.analyse(res["id"])
    return res


@tool()
def add_from_text(text: str, role: str = "", company: str = "", link: str = "", source: str = "Pasted") -> dict:
    """Track a role from pasted listing text or a screenshot transcription, then score it.

    Use this for sites that block automation (LinkedIn, Indeed, Glassdoor, ReliefWeb).

    Args:
        text: The listing text.
        role: Job title, if known (otherwise the first line is used).
        company: Employer, if known.
        link: URL of the listing.
        source: Where it came from.
    """
    return pipe().add_from_text(text, role=role, company=company, link=link, source=source)


@tool()
def add_from_url(url: str, role: str = "", company: str = "") -> dict:
    """Track a role from a URL. Reads the page only when the site allows it; otherwise asks for pasted text.

    Args:
        url: Listing URL.
        role: Job title, if known.
        company: Employer, if known.
    """
    return pipe().add_from_url(url, role=role, company=company)


@tool()
def add_listing_text(app_id: str, text: str) -> dict:
    """Attach pasted listing text to an existing record (e.g. a saved LinkedIn link) and re-score it.

    Args:
        app_id: Application id.
        text: The listing text.
    """
    return pipe().add_listing_text(app_id, text)


@tool()
def update_application(app_id: str, fields: dict, if_version: int = 0) -> dict:
    """Merge hub-schema fields into a record (e.g. your own requirements, fitScore, fitNotes, gaps, notes, contact).

    approval, decidedAt, dateApplied and status Applied are refused here: use approve/reject/mark_applied.

    Args:
        app_id: Application id.
        fields: Fields to merge. requirements is a list of {text, met} with met in yes, partial, no, unknown.
        if_version: The _version you last read; the write fails if someone changed the record since. 0 to skip.
    """
    return pipe().update_application(app_id, fields, if_version or None)


@tool()
def set_status(app_id: str, status: str, note: str = "") -> dict:
    """Move a role to Screening, Interview, Offer, Rejected, Withdrawn, Skipped or Saved/Ready (not Applied).

    Args:
        app_id: Application id.
        status: New status.
        note: What happened (logged in followUps).
    """
    return pipe().set_status(app_id, status, note)


# ---------------------------------------------------------------- analyst
@tool()
def analyse_application(app_id: str) -> dict:
    """Extract requirements, score fit 0-100, list gaps and questions only the candidate can answer. Saves the result.

    Args:
        app_id: Application id (must have listing text).
    """
    return pipe().analyse(app_id)


@tool(read_only=True)
def score_listing(role: str, listing: str, location: str = "") -> dict:
    """Score a listing against the profile without saving anything.

    Args:
        role: Job title.
        listing: Listing text.
        location: Location text.
    """
    from .analysis import analyse
    return analyse(pipe().profile, role, listing, location)


# ----------------------------------------------------------------- writer
@tool()
def draft_documents(app_id: str, formats: list[str] | None = None) -> dict:
    """Write a tailored CV and cover letter, fact-check both, save files, and set approval pending if they pass.

    Args:
        app_id: Application id.
        formats: Any of md, docx, pdf. Default all three.
    """
    return pipe().draft_documents(app_id, formats)


@tool()
def save_document_text(app_id: str, kind: str, text: str) -> dict:
    """Save your own improved CV or cover letter (Markdown). It is fact-checked first and not saved if it fails.

    Args:
        app_id: Application id.
        kind: "cv" or "cover".
        text: Full Markdown text.
    """
    return pipe().save_document_text(app_id, kind, text)


@tool(read_only=True)
def review_text(text: str, kind: str = "cv", app_id: str = "") -> dict:
    """Fact-check text against the profile: unsupported skills, numbers, employers, inflated years, placeholders.

    Args:
        text: CV, letter, answer or script text.
        kind: cv, cover, answer or script (sets the length limit).
        app_id: Optional application id, so the listing's own terms are allowed.
    """
    return pipe().review_text(text, kind, app_id or None)


@tool()
def draft_form_answers(questions: str, app_id: str = "") -> dict:
    """Answer application-form questions from recorded facts, the profile and the answer bank.

    Salary, notice, visa and similar questions come back as needs_candidate; never fill them yourself.

    Args:
        questions: The form's questions, one per line (a pasted form works).
        app_id: Save answered ones to this application's formAnswers and open ones to its questions.
    """
    return pipe().draft_form_answers(questions, app_id or None)


@tool()
def record_form_answer(app_id: str, question: str, answer: str) -> dict:
    """Save one form answer (yours or the candidate's) after a fact check.

    Args:
        app_id: Application id.
        question: The question as written on the form.
        answer: The answer.
    """
    return pipe().record_form_answer(app_id, question, answer)


# ------------------------------------------------------------ answer bank
@tool(read_only=True)
def list_answers() -> list:
    """The reusable answer bank."""
    return pipe().list_answers()


@tool()
def upsert_answer(question: str, answer: str, tags: str = "", answer_id: str = "") -> dict:
    """Add or update an answer-bank entry (fact-checked first).

    Args:
        question: The generic question.
        answer: The answer.
        tags: Comma-separated tags.
        answer_id: Existing id to update; empty to derive one from the question.
    """
    return pipe().upsert_answer(question, answer, tags, answer_id or None)


# -------------------------------------------------------------- approval
@tool()
def approve(app_id: str, note: str = "") -> dict:
    """Record the candidate's explicit yes for ONE role. Only call when the candidate said so for this role.

    Changes only approval and decidedAt. Nothing is submitted.

    Args:
        app_id: Application id.
        note: Where the approval came from (e.g. "said yes in chat 27 Oct").
    """
    return pipe().approve(app_id, note)


@tool()
def reject(app_id: str, note: str = "") -> dict:
    """Record the candidate's no for a role (approval rejected, status Skipped).

    Args:
        app_id: Application id.
        note: Reason.
    """
    return pipe().reject(app_id, note)


@tool(read_only=True)
def prepare_submission(app_id: str) -> dict:
    """Bundle CV/letter files, form answers and open questions for an APPROVED role. Errors if not approved.

    Args:
        app_id: Application id.
    """
    return pipe().prepare_submission(app_id)


@tool()
def mark_applied(app_id: str, confirmed_by: str = "candidate", applied_on: str = "") -> dict:
    """Record a confirmed submission: status Applied, dateApplied, followUp +7 days.

    Args:
        app_id: Application id.
        confirmed_by: candidate, confirmation-page or confirmation-email.
        applied_on: YYYY-MM-DD; default today.
    """
    return pipe().mark_applied(app_id, confirmed_by, applied_on or None)


# ------------------------------------------------------------ follow-ups
@tool(read_only=True)
def follow_ups(on: str = "") -> dict:
    """Applications due for a follow-up, each with a drafted check-in (never sent).

    Args:
        on: Date YYYY-MM-DD; default today.
    """
    return pipe().follow_ups(on or None)


@tool()
def log_follow_up(app_id: str, note: str, next_in_days: int = 7) -> dict:
    """Log a follow-up or a reply and set the next follow-up date.

    Args:
        app_id: Application id.
        note: What was sent or received.
        next_in_days: Days until the next follow-up (0 for none).
    """
    return pipe().log_follow_up(app_id, note, next_in_days)


@tool()
def weekly_routine(on: str = "", apply: bool = True) -> dict:
    """Monday routine: mark roles silent 21+ days after applying as Ghosted, then list follow-ups with drafts.

    Args:
        on: Date YYYY-MM-DD; default today.
        apply: False to preview without changing anything.
    """
    return pipe().weekly(on or None, apply)


# ------------------------------------------------------------------ scout
@tool(read_only=True)
def search_jobs(terms: list[str] | None = None, sources: list[str] | None = None, per_source: int = 20) -> dict:
    """Search job boards with public APIs (remotive, remoteok, weworkremotely, himalayas, jobicy). Read-only.

    Results already tracked carry inTracker; others carry a fit score. Unreachable boards are listed in errors.

    Args:
        terms: Search terms; default the profile's targets.search_terms.
        sources: Board names; default all.
        per_source: Max results per board and term.
    """
    return pipe().search(terms, sources, per_source)


@tool()
def daily_run(terms: list[str] | None = None, sources: list[str] | None = None, keep: int = 0, min_fit: int = 0,
              jobs: list[dict] | None = None) -> dict:
    """Full daily pipeline: search, dedupe, score, keep the best, draft CV+letter, save as Saved/pending, log the run.

    Nothing is submitted. Pass `jobs` (list of {role, company, link, source, location, salary, listing})
    when you found roles yourself, e.g. with your own web search.

    Args:
        terms: Search terms; default the profile's.
        sources: Board names; default all.
        keep: How many new roles to keep; default profile setting (5).
        min_fit: Minimum fit to keep; default profile setting (55).
        jobs: Candidate jobs you collected yourself instead of searching.
    """
    return pipe().daily_run(terms, sources, keep or None, min_fit or None, jobs)


# ---------------------------------------------------------------- reports
@tool(read_only=True)
def status_report(on: str = "") -> dict:
    """Pipeline counts, needs-decision list, closing soon, follow-ups, ghosting candidates, latest run.

    Args:
        on: Date YYYY-MM-DD; default today.
    """
    return pipe().status_report(on or None)


@tool(read_only=True)
def digest(on: str = "") -> str:
    """The status report as a short Markdown digest for the candidate.

    Args:
        on: Date YYYY-MM-DD; default today.
    """
    return pipe().digest(on or None)


@tool()
def export(kind: str = "dashboard", path: str = "") -> dict:
    """Write an export file and return its path.

    Args:
        kind: dashboard (HTML), csv, ics (calendar of deadlines and follow-ups), hub (hub-format folder) or bundle (one JSON file).
        path: Output path; default inside the data directory.
    """
    jp = pipe()
    if kind == "dashboard":
        return {"path": jp.dashboard(path or None)}
    if kind == "csv":
        return {"path": jp.export_csv(path or None)}
    if kind == "ics":
        return {"path": jp.export_ics(path or None)}
    if kind in ("hub", "bundle"):
        target = path or str(jp.home / ("hub-export.json" if kind == "bundle" else "hub-export"))
        return {"path": target, "counts": jp.export_hub(target, bundle=kind == "bundle")}
    raise ValueError("kind must be dashboard, csv, ics, hub or bundle")


@tool()
def import_hub(path: str, mode: str = "newer") -> dict:
    """Import records in Job Application Hub format (folder of <collection>/<id>.json, or a bundle JSON).

    Args:
        path: Folder or file path.
        mode: newer (keep the later updatedAt), overwrite, or missing (only add new ids).
    """
    return pipe().import_hub(path, mode)


@tool(read_only=True)
def history(app_id: str = "", limit: int = 50) -> list:
    """Audit log of every change, newest first.

    Args:
        app_id: Limit to one application; empty for all.
        limit: Max entries.
    """
    return pipe().history(app_id or None, limit)


# ------------------------------------------------------- schema generation
def _json_type(annotation: Any) -> dict:
    origin = typing.get_origin(annotation)
    args = [a for a in typing.get_args(annotation) if a is not type(None)]
    if origin in (typing.Union, getattr(__import__("types"), "UnionType", None)) and args:
        return _json_type(args[0])
    if annotation in (str, "str"):
        return {"type": "string"}
    if annotation in (int, "int"):
        return {"type": "integer"}
    if annotation in (float, "float"):
        return {"type": "number"}
    if annotation in (bool, "bool"):
        return {"type": "boolean"}
    if origin is list or annotation is list:
        item = _json_type(args[0]) if args else {}
        return {"type": "array", "items": item}
    if origin is dict or annotation is dict:
        return {"type": "object"}
    return {}


def _doc_parts(fn: Callable) -> tuple[str, dict[str, str]]:
    doc = inspect.getdoc(fn) or ""
    main, _, args = doc.partition("Args:")
    params: dict[str, str] = {}
    current = None
    for line in args.splitlines():
        m = re.match(r"\s{0,8}(\w+):\s*(.*)", line)
        if m and not line.startswith(" " * 12):
            current = m.group(1)
            params[current] = m.group(2).strip()
        elif current and line.strip():
            params[current] += " " + line.strip()
    return " ".join(main.split()), params


def tool_schemas(style: str = "anthropic") -> list[dict]:
    """JSON schemas for every tool. style: anthropic (input_schema) or openai (function calling)."""
    out = []
    hints_cache = {}
    for name, fn in REGISTRY.items():
        description, params = _doc_parts(fn)
        hints_cache[name] = typing.get_type_hints(fn)
        props, required = {}, []
        for pname, param in inspect.signature(fn).parameters.items():
            schema = _json_type(hints_cache[name].get(pname, str))
            if pname in params:
                schema["description"] = params[pname]
            props[pname] = schema
            if param.default is inspect.Parameter.empty:
                required.append(pname)
        input_schema = {"type": "object", "properties": props, "required": required}
        if style == "openai":
            out.append({"type": "function", "function": {"name": name, "description": description, "parameters": input_schema}})
        else:
            out.append({"name": name, "description": description, "input_schema": input_schema})
    return out


def call_tool(name: str, arguments: dict | None = None) -> Any:
    """Dispatch a tool call by name; errors come back as {"error": ...} so agents can recover."""
    fn = REGISTRY.get(name)
    if fn is None:
        return {"error": f"unknown tool {name!r}", "tools": sorted(REGISTRY)}
    try:
        return fn(**(arguments or {}))
    except ApprovalRequired as exc:
        return {"error": str(exc), "kind": "approval_required"}
    except (KeyError, ValueError, TypeError, PermissionError) as exc:
        return {"error": str(exc.args[0]) if exc.args else str(exc), "kind": type(exc).__name__}


def call_tool_json(name: str, arguments_json: str) -> str:
    return json.dumps(call_tool(name, json.loads(arguments_json or "{}")), ensure_ascii=False, default=str)
