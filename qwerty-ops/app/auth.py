"""Shared-secret API key auth -- the same X-API-Key pattern ITFlow's own
API uses (see itflow-bridge/itflow_client.py).

Guards both faces of qwerty-ops: the REST API (app/api.py, normally
:8900) and, when run over HTTP instead of stdio, the MCP server
(app/mcp_server.py, normally :8901). Set QWERTYOPS_API_KEY to turn it on
-- leave it unset and nothing is enforced, which is fine for local dev
behind nothing but localhost, and never fine for anything reachable off
the box (that's exactly the gap this closes).
"""
from __future__ import annotations

import os

from starlette.middleware.base import BaseHTTPMiddleware
from starlette.requests import Request
from starlette.responses import JSONResponse
from starlette.types import ASGIApp, Receive, Scope, Send

# Paths that stay reachable with no key -- just enough for a reverse
# proxy or load balancer's own health check, nothing that holds data.
OPEN_PATHS = {"/health"}


def _configured_key(api_key: str | None) -> str:
    return api_key if api_key is not None else os.environ.get("QWERTYOPS_API_KEY", "")


class ApiKeyMiddleware(BaseHTTPMiddleware):
    """For the FastAPI app in app/api.py -- an ordinary Starlette
    middleware, so it plays nicely with FastAPI's own routing and error
    handling."""

    def __init__(self, app, api_key: str | None = None):
        super().__init__(app)
        self.api_key = _configured_key(api_key)

    async def dispatch(self, request: Request, call_next):
        if not self.api_key or request.url.path in OPEN_PATHS:
            return await call_next(request)
        if request.headers.get("x-api-key") != self.api_key:
            return JSONResponse({"detail": "missing or invalid X-API-Key"}, status_code=401)
        return await call_next(request)


class RawApiKeyMiddleware:
    """For a bare ASGI app -- specifically the MCP server's
    streamable_http_app(), which is a plain Starlette app with no
    FastAPI-style Depends/middleware stack of its own to hook into."""

    def __init__(self, app: ASGIApp, api_key: str | None = None):
        self.app = app
        self.api_key = _configured_key(api_key)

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
