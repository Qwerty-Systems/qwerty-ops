"""Unit tests against a mocked HTTP layer -- no live ITFlow instance
needed. Run: pytest test_itflow_client.py
"""
import os

os.environ.setdefault("ITFLOW_BASE_URL", "https://itflow.example.com")
os.environ.setdefault("ITFLOW_API_KEY", "test-key")

import httpx
import pytest

from itflow_client import ITFlowClient, ITFlowError


def make_client(handler) -> ITFlowClient:
    transport = httpx.MockTransport(handler)
    c = ITFlowClient()
    c._client = httpx.Client(transport=transport, headers={"X-API-Key": "test-key"})
    return c


def test_list_clients_parses_data():
    def handler(request):
        assert request.headers["x-api-key"] == "test-key"
        assert request.url.path == "/api/v1/clients/read.php"
        return httpx.Response(200, json={
            "success": "True", "count": 1,
            "data": [{"client_id": "1", "client_name": "Acme"}],
        })
    c = make_client(handler)
    rows = c.list_clients()
    assert rows[0]["client_name"] == "Acme"


def test_create_ticket_returns_insert_id():
    def handler(request):
        assert request.url.path == "/api/v1/tickets/create.php"
        return httpx.Response(200, json={"success": "True", "count": "1", "data": [{"insert_id": 1880}]})
    c = make_client(handler)
    assert c.create_ticket(client_id=1, subject="Backup failed") == 1880


def test_failure_raises_itfloweror():
    def handler(request):
        return httpx.Response(200, json={"success": "False", "error": "bad key"})
    c = make_client(handler)
    with pytest.raises(ITFlowError):
        c.list_clients()
