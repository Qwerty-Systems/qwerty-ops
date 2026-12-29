"""MCP server: exposes every jobpipe tool to any MCP-capable AI (Claude Desktop, Claude Code, Cursor...).

Run:  jobpipe-mcp            (stdio, for desktop clients)
      jobpipe-mcp --http     (streamable HTTP on 127.0.0.1:8765)
"""

from __future__ import annotations

import argparse
import functools
import os

from . import tools

INSTRUCTIONS = """jobpipe runs a job application pipeline for one candidate.
Rules you must follow:
1. Never submit, send or post anything outward. approve() records the candidate's yes for one role only when
   they gave it; prepare_submission() refuses without it; the candidate (or their own browser session) submits.
2. Never invent facts. Every claim must come from get_profile() or from the candidate. When a form needs salary,
   notice period, visa status or similar, report it as a question; record it with set_fact() only in the
   candidate's own words.
3. Run review_text() on anything you write; save_document_text() and record_form_answer() refuse failing text.
4. Do not scrape sites that block automation (LinkedIn, Indeed, Glassdoor, ReliefWeb); ask for pasted text and
   use add_from_text() or add_listing_text().
Start with status_report() or digest() to see where things stand."""


def _guard(fn):
    @functools.wraps(fn)
    def wrapper(*args, **kwargs):
        try:
            return fn(*args, **kwargs)
        except tools.ApprovalRequired as exc:
            return {"error": str(exc), "kind": "approval_required"}
        except (KeyError, ValueError, PermissionError) as exc:
            return {"error": str(exc.args[0]) if exc.args else str(exc), "kind": type(exc).__name__}
    return wrapper


def build_server():
    try:  # mcp >= 2
        from mcp.server.mcpserver import MCPServer as Server
    except ImportError:  # mcp 1.x
        try:
            from mcp.server.fastmcp import FastMCP as Server
        except ImportError as exc:
            raise SystemExit("The MCP server needs the mcp package: pip install 'jobpipe[mcp]'") from exc
    try:
        from mcp.types import ToolAnnotations
    except ImportError:  # pragma: no cover
        ToolAnnotations = None

    server = Server("jobpipe", instructions=INSTRUCTIONS)
    for name, fn in tools.REGISTRY.items():
        kwargs = {"name": name}
        if ToolAnnotations is not None:
            kwargs["annotations"] = ToolAnnotations(readOnlyHint=name in tools.READ_ONLY, openWorldHint=name in
                                                    {"search_jobs", "daily_run", "add_from_url"})
        server.tool(**kwargs)(_guard(fn))
    return server


def main(argv: list[str] | None = None) -> None:
    parser = argparse.ArgumentParser(prog="jobpipe-mcp", description=__doc__)
    parser.add_argument("--home", help="data directory (default $JOBPIPE_HOME or ~/.jobpipe)")
    parser.add_argument("--http", action="store_true", help="serve streamable HTTP instead of stdio")
    parser.add_argument("--port", type=int, default=8765)
    args = parser.parse_args(argv)
    if args.home:
        os.environ["JOBPIPE_HOME"] = args.home
    server = build_server()
    if args.http:
        try:
            server.run("streamable-http", host="127.0.0.1", port=args.port)
        except TypeError:  # mcp 1.x takes host/port from settings
            server.settings.host, server.settings.port = "127.0.0.1", args.port
            server.run("streamable-http")
    else:
        server.run("stdio")


if __name__ == "__main__":
    main()
