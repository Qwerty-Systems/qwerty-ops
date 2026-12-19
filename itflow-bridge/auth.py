"""Shared-secret API key auth for itflow-bridge's MCP-over-HTTP endpoint
-- the same X-API-Key pattern ITFlow's own API uses (see
itflow_client.py), just guarding the bridge itself this time rather than
ITFlow. Set ITFLOW_BRIDGE_API_KEY to turn it on (not to be confused with
ITFLOW_API_KEY, which is this bridge's own outbound key *into* ITFlow);
leave it unset and nothing is enforced.
"""
from __future__ import annotations

import os

from starlette.responses import JSONResponse
from starlette.types import ASGIApp, Receive, Scope, Send


class ApiKeyMiddleware:
    def __init__(self, app: ASGIApp, api_key: str | None = None):
        self.app = app
        self.api_key = api_key if api_key is not None else os.environ.get("ITFLOW_BRIDGE_API_KEY", "")

    async def __call__(self, scope: Scope, receive: Receive, send: Send) -> None:
        if scope["type"] != "http" or not self.api_key:
            await self.app(scope, receive, send)
            return
        headers = dict(scope.get("headers") or [])
        if headers.get(b"x-api-key", b"").decode() != self.api_key:
            response = JSONResponse({"detail": "missing or invalid X-API-Key"}, status_code=401)
            await response(scope, receive, send)
            return
        await self.app(scope, receive, send)
