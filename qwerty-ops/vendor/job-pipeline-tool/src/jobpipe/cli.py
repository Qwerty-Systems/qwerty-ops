"""Command line interface. Every command prints JSON with --json, so scripts and AIs can parse it."""

from __future__ import annotations

import argparse
import json
import os
import sys
from pathlib import Path

from . import tools
from .api import ApprovalRequired, JobPipe


def _out(data, as_json: bool) -> None:
    if isinstance(data, str) and not as_json:
        print(data)
    else:
        print(json.dumps(data, indent=2, ensure_ascii=False, default=str))


def _read_text(value: str | None) -> str:
    if value in (None, "-"):
        return sys.stdin.read()
    path = Path(value)
    return path.read_text(encoding="utf-8") if path.exists() else value


def _table(apps: list[dict]) -> str:
    if not apps:
        return "No applications."
    rows = [(a.get("id", ""), a.get("status", ""), a.get("approval", ""), str(a.get("fitScore", "")),
             f"{a.get('role', '')} @ {a.get('company', '')}") for a in apps]
    widths = [max(len(r[i]) for r in rows) for i in range(4)]
    return "\n".join(f"{r[0]:<{widths[0]}}  {r[1]:<{widths[1]}}  {r[2]:<{widths[2]}}  {r[3]:>{widths[3]}}  {r[4]}" for r in rows)


def build_parser() -> argparse.ArgumentParser:
    p = argparse.ArgumentParser(prog="jobpipe", description="Job application pipeline for people and AI agents.")
    p.add_argument("--home", help="data directory (default $JOBPIPE_HOME or ~/.jobpipe)")
    p.add_argument("--json", action="store_true", help="print JSON output")
    sub = p.add_subparsers(dest="cmd", required=True)

    s = sub.add_parser("init", help="set up the data directory")
    s.add_argument("--profile", help="path to your profile.json")
    s.add_argument("--hub", help="hub-data folder or bundle to import")

    sub.add_parser("status", help="digest: decisions, deadlines, follow-ups")
    s = sub.add_parser("list", help="list applications")
    s.add_argument("--status", default="")
    s.add_argument("--approval", default=None)
    s.add_argument("--query", default="")
    s.add_argument("--min-fit", type=int, default=None)
    s = sub.add_parser("show", help="show one application")
    s.add_argument("id")

    s = sub.add_parser("add", help="track a role")
    s.add_argument("role")
    s.add_argument("company")
    for flag in ("link", "source", "location", "salary", "deadline", "notes"):
        s.add_argument(f"--{flag}", default="")
    s.add_argument("--listing", help="listing text, a file path, or - for stdin")
    s = sub.add_parser("paste", help="track a role from pasted listing text (file or stdin)")
    s.add_argument("file", nargs="?", default="-")
    for flag in ("role", "company", "link"):
        s.add_argument(f"--{flag}", default="")
    s.add_argument("--source", default="Pasted")
    s = sub.add_parser("url", help="track a role from a URL (reads it only if the site allows)")
    s.add_argument("url")
    s = sub.add_parser("listing", help="attach listing text to an existing record")
    s.add_argument("id")
    s.add_argument("file", nargs="?", default="-")

    s = sub.add_parser("analyse", help="score fit and extract requirements")
    s.add_argument("id")
    s = sub.add_parser("draft", help="tailored CV and cover letter, fact-checked")
    s.add_argument("id")
    s.add_argument("--formats", default="md,docx,pdf")
    s = sub.add_parser("review", help="fact-check a text file against the profile")
    s.add_argument("file")
    s.add_argument("--kind", default="cv", choices=["cv", "cover", "answer", "script"])
    s.add_argument("--id", default=None)
    s = sub.add_parser("answer", help="draft answers to form questions (one per line)")
    s.add_argument("file", nargs="?", default="-")
    s.add_argument("--id", default=None)
    s = sub.add_parser("bank", help="answer bank: list, or add with --question/--answer")
    s.add_argument("--question")
    s.add_argument("--answer")
    s.add_argument("--tags", default="")
    s = sub.add_parser("fact", help="record a fact only you know (salary, notice period...)")
    s.add_argument("key", nargs="?")
    s.add_argument("value", nargs="?")

    s = sub.add_parser("approve", help="your explicit yes for one role (submits nothing)")
    s.add_argument("id")
    s.add_argument("--note", default="")
    s = sub.add_parser("reject", help="skip a role")
    s.add_argument("id")
    s.add_argument("--note", default="")
    s = sub.add_parser("package", help="submission package for an approved role")
    s.add_argument("id")
    s = sub.add_parser("assist", help="open the form in your browser and pre-fill it (never submits)")
    s.add_argument("id")
    s = sub.add_parser("applied", help="record a confirmed submission")
    s.add_argument("id")
    s.add_argument("--confirmed-by", default="candidate", choices=["candidate", "confirmation-page", "confirmation-email"])
    s.add_argument("--on", default=None)
    s = sub.add_parser("set-status", help="Screening, Interview, Offer, Rejected, Withdrawn...")
    s.add_argument("id")
    s.add_argument("status")
    s.add_argument("--note", default="")

    s = sub.add_parser("followups", help="follow-ups due, with drafted messages")
    s.add_argument("--on", default=None)
    s = sub.add_parser("log", help="log a follow-up or reply")
    s.add_argument("id")
    s.add_argument("note")
    s.add_argument("--next", type=int, default=7)
    s = sub.add_parser("weekly", help="Monday routine: mark Ghosted, list follow-ups")
    s.add_argument("--on", default=None)
    s.add_argument("--dry-run", action="store_true")

    s = sub.add_parser("search", help="search job boards (read-only)")
    s.add_argument("terms", nargs="*")
    s.add_argument("--sources", default="")
    s.add_argument("--limit", type=int, default=20)
    s = sub.add_parser("daily", help="daily run: search, score, draft, save as pending (submits nothing)")
    s.add_argument("terms", nargs="*")
    s.add_argument("--sources", default="")
    s.add_argument("--keep", type=int, default=None)
    s.add_argument("--min-fit", type=int, default=None)
    s.add_argument("--jobs", help="JSON file of jobs you collected yourself")

    s = sub.add_parser("export", help="dashboard | csv | ics | hub | bundle")
    s.add_argument("kind", choices=["dashboard", "csv", "ics", "hub", "bundle"])
    s.add_argument("--path", default="")
    s = sub.add_parser("import", help="import hub-format data")
    s.add_argument("path")
    s.add_argument("--mode", default="newer", choices=["newer", "overwrite", "missing"])
    s = sub.add_parser("history", help="audit log")
    s.add_argument("id", nargs="?")

    s = sub.add_parser("tools", help="print tool schemas for any AI (anthropic or openai style)")
    s.add_argument("--style", default="anthropic", choices=["anthropic", "openai"])
    s = sub.add_parser("tool", help="call any tool by name with JSON arguments")
    s.add_argument("name")
    s.add_argument("arguments", nargs="?", default="{}")
    sub.add_parser("mcp-config", help="print a config snippet for MCP clients")
    s = sub.add_parser("ui", help="open the Job Application Hub in your browser (local web app)")
    s.add_argument("--port", type=int, default=8766)
    s.add_argument("--no-browser", action="store_true")
    return p


def run(args: argparse.Namespace):  # noqa: C901 - a flat dispatcher reads best here
    jp = JobPipe(args.home)
    tools.set_pipe(jp)
    c = args.cmd
    if c == "init":
        return jp.init(args.profile, args.hub)
    if c == "status":
        return jp.status_report() if args.json else jp.digest()
    if c == "list":
        apps = jp.list_applications(args.status or None, args.approval, args.query or None, args.min_fit)
        return apps if args.json else _table(apps)
    if c == "show":
        return jp.get_application(args.id)
    if c == "add":
        return tools.add_application(args.role, args.company, args.link, args.source, args.location, args.salary,
                                     args.deadline, _read_text(args.listing) if args.listing else "", args.notes)
    if c == "paste":
        return jp.add_from_text(_read_text(args.file), args.role, args.company, args.link, args.source)
    if c == "url":
        return jp.add_from_url(args.url)
    if c == "listing":
        return jp.add_listing_text(args.id, _read_text(args.file))
    if c == "analyse":
        return jp.analyse(args.id)
    if c == "draft":
        return jp.draft_documents(args.id, args.formats.split(","))
    if c == "review":
        return jp.review_text(_read_text(args.file), args.kind, args.id)
    if c == "answer":
        return jp.draft_form_answers(_read_text(args.file), args.id)
    if c == "bank":
        if args.question and args.answer:
            return jp.upsert_answer(args.question, args.answer, args.tags)
        return jp.list_answers()
    if c == "fact":
        if args.key and args.value:
            return jp.set_fact(args.key, args.value)
        return {"facts": jp.profile.get("facts") or {}, "missing": jp.missing_facts()}
    if c == "approve":
        return jp.approve(args.id, args.note)
    if c == "reject":
        return jp.reject(args.id, args.note)
    if c == "package":
        return jp.prepare_submission(args.id)
    if c == "assist":
        from .submit import assist
        return assist(args.id, args.home)
    if c == "applied":
        return jp.mark_applied(args.id, args.confirmed_by, args.on)
    if c == "set-status":
        return jp.set_status(args.id, args.status, args.note)
    if c == "followups":
        return jp.follow_ups(args.on)
    if c == "log":
        return jp.log_follow_up(args.id, args.note, args.next)
    if c == "weekly":
        return jp.weekly(args.on, apply=not args.dry_run)
    if c == "search":
        res = jp.search(args.terms or None, [s for s in args.sources.split(",") if s] or None, args.limit)
        if args.json:
            return res
        lines = [f"{j.get('fitScore', '--'):>3}  {j['role']} @ {j['company']} ({j['source']})"
                 + (f"  [tracked: {j['inTracker']}]" if j.get("inTracker") else "") + f"\n     {j['link']}"
                 for j in res["jobs"]]
        if res["errors"]:
            lines.append("Unreachable: " + "; ".join(f"{k}: {v}" for k, v in res["errors"].items()))
        return "\n".join(lines) or "No results."
    if c == "daily":
        jobs = json.loads(Path(args.jobs).read_text(encoding="utf-8")) if args.jobs else None
        res = jp.daily_run(args.terms or None, [s for s in args.sources.split(",") if s] or None,
                           args.keep, args.min_fit, jobs)
        return res if args.json else f"{res['summary']}\n\n{res['digest']}"
    if c == "export":
        return tools.export(args.kind, args.path)
    if c == "import":
        return jp.import_hub(args.path, args.mode)
    if c == "history":
        return jp.history(args.id)
    if c == "tools":
        return tools.tool_schemas(args.style)
    if c == "tool":
        return tools.call_tool(args.name, json.loads(_read_text(args.arguments)))
    if c == "ui":
        from .ui import serve
        serve(args.home, args.port, not args.no_browser)
        return "Stopped."
    if c == "mcp-config":
        return {"mcpServers": {"jobpipe": {"command": "jobpipe-mcp",
                                           "env": {"JOBPIPE_HOME": str(jp.home)}}}}
    raise SystemExit(f"unknown command {c}")


def main(argv: list[str] | None = None) -> int:
    argv = list(sys.argv[1:] if argv is None else argv)
    as_json = "--json" in argv  # accept --json anywhere on the line
    argv = [a for a in argv if a != "--json"]
    args = build_parser().parse_args(argv)
    args.json = as_json
    if args.home:
        os.environ["JOBPIPE_HOME"] = args.home
    try:
        _out(run(args), args.json)
        return 0
    except ApprovalRequired as exc:
        print(f"Approval required: {exc}", file=sys.stderr)
        return 3
    except (KeyError, ValueError, FileNotFoundError, RuntimeError) as exc:
        print(f"Error: {exc.args[0] if exc.args else exc}", file=sys.stderr)
        return 2


if __name__ == "__main__":
    sys.exit(main())
