"""Thin client for the ITFlow REST API.

Base URL pattern: https://<host>/api/v1/<kind>/<action>.php
Auth: X-API-Key header. Responses use the string "True"/"False" for
success, not a JSON boolean -- ITFlow's own quirk, handled here so
callers get real Python bools.

Verify endpoint names against your own ITFlow version's API docs
(Settings -> API Keys in the ITFlow UI, and https://docs.itflow.org/api)
before relying on anything beyond clients/read and tickets/create, which
are the two documented examples this was built against.
"""
from __future__ import annotations

import os
from typing import Any, Optional

import httpx


class ITFlowError(RuntimeError):
    pass


class ITFlowClient:
    def __init__(self, base_url: Optional[str] = None, api_key: Optional[str] = None, timeout: float = 15.0):
        self.base_url = (base_url or os.environ["ITFLOW_BASE_URL"]).rstrip("/")
        self.api_key = api_key or os.environ["ITFLOW_API_KEY"]
        self._client = httpx.Client(timeout=timeout, headers={"X-API-Key": self.api_key})

    def _url(self, kind: str, action: str) -> str:
        return f"{self.base_url}/api/v1/{kind}/{action}.php"

    def _call(self, kind: str, action: str, method: str = "GET", params: dict | None = None,
               json: dict | None = None) -> dict:
        url = self._url(kind, action)
        resp = self._client.request(method, url, params=params, json=json)
        resp.raise_for_status()
        body = resp.json()
        if str(body.get("success")).lower() != "true":
            raise ITFlowError(f"{kind}/{action} failed: {body}")
        return body

    # ------------------------------------------------------------ clients --

    def list_clients(self, limit: int = 50) -> list[dict]:
        return self._call("clients", "read", params={"limit": limit}).get("data", [])

    def get_client(self, client_id: int) -> Optional[dict]:
        rows = self._call("clients", "read", params={"client_id": client_id}).get("data", [])
        return rows[0] if rows else None

    def create_client(self, client_name: str, client_type: str = "") -> int:
        body: dict[str, Any] = {"client_name": client_name}
        if client_type:
            body["client_type"] = client_type
        result = self._call("clients", "create", method="POST", json=body)
        return int(result["data"][0]["insert_id"])

    # ------------------------------------------------------------ tickets --

    def create_ticket(self, client_id: int, subject: str, priority: str = "Normal",
                       details: str = "") -> int:
        body: dict[str, Any] = {
            "client_id": client_id,
            "ticket_subject": subject,
            "ticket_priority": priority,
        }
        if details:
            body["ticket_details"] = details
        result = self._call("tickets", "create", method="POST", json=body)
        return int(result["data"][0]["insert_id"])

    def list_tickets(self, client_id: Optional[int] = None, limit: int = 50) -> list[dict]:
        params: dict[str, Any] = {"limit": limit}
        if client_id is not None:
            params["client_id"] = client_id
        return self._call("tickets", "read", params=params).get("data", [])
