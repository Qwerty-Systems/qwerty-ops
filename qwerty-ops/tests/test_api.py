import importlib
import os
import tempfile

import pytest
from fastapi.testclient import TestClient

tmp = tempfile.mkdtemp()
os.environ["QWERTYOPS_HOME"] = tmp


def _fresh_app():
    """app.api wires up its middleware (which reads QWERTYOPS_API_KEY) and
    its /mcp mount at import time, so each test that needs a particular
    key setting reloads the module after setting the env var. The mounted
    MCP app's session manager can only be .run() once per instance, so
    app.mcp_server has to be reloaded too -- otherwise two TestClients in
    the same test session would share one (already-started) instance."""
    from app import mcp_server as mcp_module
    importlib.reload(mcp_module)
    from app import api as api_module
    importlib.reload(api_module)
    return api_module.app


@pytest.fixture
def no_auth_client():
    os.environ.pop("QWERTYOPS_API_KEY", None)
    with TestClient(_fresh_app()) as client:
        yield client


@pytest.fixture
def auth_client():
    os.environ["QWERTYOPS_API_KEY"] = "test-secret-key"
    try:
        with TestClient(_fresh_app()) as client:
            yield client
    finally:
        os.environ.pop("QWERTYOPS_API_KEY", None)


def test_health_is_always_open_even_with_a_key_set(auth_client):
    resp = auth_client.get("/health")
    assert resp.status_code == 200
    assert resp.json() == {"ok": True}


def test_without_a_configured_key_nothing_is_enforced(no_auth_client):
    resp = no_auth_client.post("/ideas", json={"title": "Open by default idea"})
    assert resp.status_code == 200


def test_with_a_configured_key_requests_without_it_are_rejected(auth_client):
    resp = auth_client.post("/ideas", json={"title": "Should be blocked"})
    assert resp.status_code == 401


def test_with_a_configured_key_the_right_header_is_accepted(auth_client):
    resp = auth_client.post(
        "/ideas", json={"title": "Should go through"}, headers={"X-API-Key": "test-secret-key"}
    )
    assert resp.status_code == 200
    assert resp.json()["title"] == "Should go through"


def test_with_a_configured_key_the_wrong_header_is_rejected(auth_client):
    resp = auth_client.post(
        "/ideas", json={"title": "Wrong key"}, headers={"X-API-Key": "nope"}
    )
    assert resp.status_code == 401


def test_mcp_is_mounted_and_covered_by_the_same_auth(auth_client, no_auth_client):
    # No body needed to prove it's routed and gated -- a GET to a
    # streamable-http MCP endpoint without the right Accept/session
    # headers returns a 4xx from the MCP layer itself, not a 404 from
    # FastAPI's router, which is enough to prove it's mounted; with an
    # api key configured and none supplied, our own middleware should
    # reject it first with 401, before it ever reaches the MCP app.
    resp = auth_client.post("/mcp", json={"jsonrpc": "2.0", "id": 1, "method": "ping"})
    assert resp.status_code == 401

    resp = no_auth_client.post("/mcp", json={"jsonrpc": "2.0", "id": 1, "method": "ping"})
    assert resp.status_code != 404
