"""Read-only bridge to KinectSuite's local HTTP API for the Lab screen.

KinectSuite (vendored in full under vendor/KinectSuite -- see its
docs/INTEGRATIONS.md) runs as a standalone WPF/.NET app on the home PC. It
exposes a small local HTTP API (Core/Networking/ApiServer.cs) that is
explicitly documented as unauthenticated and LAN-only by design -- it's
built on HttpListener with no auth, Origin/Host checks only, and the
project's own docs say not to expose it to the open internet without a
reverse proxy/auth in front of it.

This module never drives KinectSuite -- same read-only, degrade-honestly
pattern as itflow_client.py and jobpipe_client.py. It only reads the one
endpoint the real API actually exposes for overall health:

    GET {KINECTSUITE_API_URL}/api/status -> {"sensorConnected": bool,
                                              "eventBusRunning": bool}

That's deliberately all it reads. The API does NOT report live state for
the individual agents (Kin/Hands/Eyes/Ledger/Builder/Pulse) documented in
docs/AGENT.md -- there's no endpoint for that today -- so the Lab screen
shows the agent roster as reference information, not live status, rather
than fabricating per-agent dots the real system can't back up.

Degrades honestly:
- KINECTSUITE_API_URL not set -> KinectSuiteNotConfigured
- set, but the request fails (home PC off, API not running, not reachable
  from wherever this app runs, since the API is LAN-only by design)
  -> KinectSuiteUnavailable
Callers should fall back to an honest stub on either, never fabricate data.
"""

from __future__ import annotations

import os

import httpx


class KinectSuiteNotConfigured(RuntimeError):
    """KINECTSUITE_API_URL isn't set, so there's nowhere to read status from."""


class KinectSuiteUnavailable(RuntimeError):
    """KINECTSUITE_API_URL is set, but the request to it failed."""


def is_configured() -> bool:
    return bool(os.environ.get("KINECTSUITE_API_URL"))


def status(timeout: float = 3.0) -> dict:
    """The real API's one health endpoint: sensor + event-bus state only."""
    base_url = os.environ.get("KINECTSUITE_API_URL", "").rstrip("/")
    if not base_url:
        raise KinectSuiteNotConfigured("KINECTSUITE_API_URL is not set")
    try:
        resp = httpx.get(f"{base_url}/api/status", timeout=timeout)
        resp.raise_for_status()
        return resp.json()
    except (httpx.HTTPError, ValueError) as exc:
        raise KinectSuiteUnavailable(str(exc)) from exc
