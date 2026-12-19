"""MCP server exposing your ITFlow instance as agent tools: clients and
tickets for now (the two endpoints ITFlow's own docs show in full).
Add more methods to itflow_client.ITFlowClient and mirror them here as
you confirm each endpoint against your ITFlow version's API docs.

Config via environment:
  ITFLOW_BASE_URL       e.g. https://itflow.qwerty.co.ke
  ITFLOW_API_KEY        an API key from ITFlow's Settings -> API Keys
                        (this bridge's own key INTO ITFlow)
  ITFLOW_BRIDGE_API_KEY an X-API-Key this bridge itself will require in
                        --http mode (not to be confused with the above);
                        unset, --http mode is unauthenticated -- only run
                        it that way behind something trusted
  ITFLOW_BRIDGE_HOST    default 0.0.0.0 (--http mode)
  ITFLOW_BRIDGE_PORT    default 8902 (--http mode)

Run (stdio):  python mcp_server.py
Run (http):   python mcp_server.py --http   # 0.0.0.0:8902/mcp by default
"""
from __future__ import annotations

import os
import sys

from mcp.server.fastmcp import FastMCP

from auth import ApiKeyMiddleware
from itflow_client import ITFlowClient, ITFlowError

mcp = FastMCP("itflow-bridge")
_client: ITFlowClient | None = None


def client() -> ITFlowClient:
    global _client
    if _client is None:
        _client = ITFlowClient()
    return _client


@mcp.tool()
def itflow_list_clients(limit: int = 50) -> list[dict]:
    """List clients in ITFlow (id, name, type)."""
    return client().list_clients(limit=limit)


@mcp.tool()
def itflow_get_client(client_id: int) -> dict | None:
    """Get one ITFlow client's record by id."""
    return client().get_client(client_id)


@mcp.tool()
def itflow_create_client(client_name: str, client_type: str = "") -> dict:
    """Create a new client in ITFlow (e.g. when a lead is Won). Returns
    the new client_id."""
    try:
        cid = client().create_client(client_name, client_type)
        return {"client_id": cid}
    except ITFlowError as e:
        return {"error": str(e)}


@mcp.tool()
def itflow_create_ticket(client_id: int, subject: str, priority: str = "Normal", details: str = "") -> dict:
    """Open a support ticket in ITFlow for a client. priority: Low, Normal, High, Critical."""
    try:
        tid = client().create_ticket(client_id, subject, priority, details)
        return {"ticket_id": tid}
    except ITFlowError as e:
        return {"error": str(e)}


@mcp.tool()
def itflow_list_tickets(client_id: int | None = None, limit: int = 50) -> list[dict]:
    """List tickets, optionally filtered to one client."""
    return client().list_tickets(client_id=client_id, limit=limit)


if __name__ == "__main__":
    if "--http" in sys.argv:
        import uvicorn

        host = os.environ.get("ITFLOW_BRIDGE_HOST", "0.0.0.0")
        port = int(os.environ.get("ITFLOW_BRIDGE_PORT", "8902"))
        api_key = os.environ.get("ITFLOW_BRIDGE_API_KEY", "")
        if not api_key:
            print(
                "WARNING: ITFLOW_BRIDGE_API_KEY is not set -- the MCP HTTP endpoint "
                "is unauthenticated. Set it, or only expose this behind something "
                "trusted (a tunnel, a VPN, localhost).",
                file=sys.stderr,
            )
        app = ApiKeyMiddleware(mcp.streamable_http_app(), api_key=api_key)
        uvicorn.run(app, host=host, port=port, log_level=mcp.settings.log_level.lower())
    else:
        mcp.run()
