"""MCP server exposing your ITFlow instance as agent tools: clients and
tickets for now (the two endpoints ITFlow's own docs show in full).
Add more methods to itflow_client.ITFlowClient and mirror them here as
you confirm each endpoint against your ITFlow version's API docs.

Config via environment:
  ITFLOW_BASE_URL   e.g. https://itflow.qwerty.co.ke
  ITFLOW_API_KEY    an API key from ITFlow's Settings -> API Keys

Run (stdio):  python mcp_server.py
Run (http):   python mcp_server.py --http   # 127.0.0.1:8902/mcp
"""
from __future__ import annotations

import sys

from mcp.server.fastmcp import FastMCP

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
        mcp.run(transport="streamable-http")
    else:
        mcp.run()
