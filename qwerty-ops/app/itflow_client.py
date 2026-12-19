"""Minimal, read-only ITFlow REST client for the Clients screen.

itflow-bridge (a separate process/repo in this stack) already has a fuller
client (itflow-bridge/itflow_client.py) exposed over MCP tools, for the
agent to call. This is deliberately a smaller, standalone copy of the same
pattern -- just enough to list clients for a human looking at the web UI
-- because the web process has no MCP client of its own and shouldn't need
one just to read a list for display. If the two ever need to diverge
further, that's fine; they're not meant to be the same module.

Needs ITFLOW_BASE_URL and ITFLOW_API_KEY in the environment (the same two
values itflow-bridge already uses -- see .env.example). Both unset is a
normal, supported state: callers should treat ITFlowNotConfigured as "skip
this, show the fallback," not as an error to surface.
"""
from __future__ import annotations

import os
from typing import Optional

import httpx


class ITFlowNotConfigured(RuntimeError):
    """ITFLOW_BASE_URL / ITFLOW_API_KEY aren't set -- expected until the
    operator wires ITFlow in, not a bug."""


class ITFlowUnavailable(RuntimeError):
    """Configured, but the request itself failed (network, auth, ITFlow
    down) -- also not fatal to the page that asked, just worth logging."""


def list_clients(limit: int = 50, timeout: float = 5.0) -> list[dict]:
    base_url = os.environ.get("ITFLOW_BASE_URL", "").rstrip("/")
    api_key = os.environ.get("ITFLOW_API_KEY", "")
    if not base_url or not api_key:
        raise ITFlowNotConfigured("ITFLOW_BASE_URL / ITFLOW_API_KEY not set")
    try:
        resp = httpx.get(
            f"{base_url}/api/v1/clients/read.php",
            params={"limit": limit},
            headers={"X-API-Key": api_key},
            timeout=timeout,
        )
        resp.raise_for_status()
        body = resp.json()
    except (httpx.HTTPError, ValueError) as exc:
        raise ITFlowUnavailable(str(exc)) from exc
    if str(body.get("success")).lower() != "true":
        raise ITFlowUnavailable(f"clients/read failed: {body}")
    return body.get("data", [])


def is_configured() -> bool:
    return bool(os.environ.get("ITFLOW_BASE_URL")) and bool(os.environ.get("ITFLOW_API_KEY"))
