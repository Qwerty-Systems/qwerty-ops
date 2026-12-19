"""Shared-secret API key auth -- the same X-API-Key pattern ITFlow's own
API uses (see itflow-bridge/itflow_client.py).

Guards both faces of qwerty-ops: the REST API (app/api.py, normally
:8900) and, when run over HTTP instead of stdio, the MCP server
(app/mcp_server.py, normally :8901). Set QWERTYOPS_API_KEY to turn it on
-- leave it unset and nothing is enforced, which is fine for local dev
behind nothing but localhost, and never fine for anything reachable off
the box (that's exactly the gap this closes).

The REST/MCP side (agent, curl, mcp-config.json) sends the key as the
X-API-Key header every time, same as before. The browser side (the real
HTML frontend under app/templates) can't realistically attach a custom
header to every link click and full-page navigation, so ApiKeyMiddleware
also accepts the key from a cookie (COOKIE_NAME) -- set once at /login,
then sent automatically by the browser on every same-origin request,
fetch() calls from the UI's own JS included. A browser request (one that
says it wants HTML) with neither a valid header nor a valid cookie is
redirected to /login instead of getting a bare 401, since a person can
act on a login form and can't act on a JSON error body.
"""
from __future__ import annotations

import os

from starlette.middleware.base import BaseHTTPMiddleware
from starlette.requests import Request
from starlette.responses import JSONResponse, RedirectResponse
from starlette.types import ASGIApp, Receive, Scope, Send

# Paths that stay reachable with no key -- just enough for a reverse
# proxy or load balancer's own health check and the login form itself,
# nothing that holds data.
OPEN_PATHS = {"/health", "/login"}

COOKIE_NAME = "qwerty_ops_key"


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
        if request.headers.get("x-api-key") == self.api_key:
            return await call_next(request)
        if request.cookies.get(COOKIE_NAME) == self.api_key:
            return await call_next(request)
        if "text/html" in request.headers.get("accept", ""):
            return RedirectResponse(f"/login?next={request.url.path}", status_code=303)
        return JSONResponse({"detail": "missing or invalid X-API-Key"}, status_code=401)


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
