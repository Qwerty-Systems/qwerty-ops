import importlib
import os
import tempfile

import pytest
from fastapi.testclient import TestClient

tmp = tempfile.mkdtemp()
os.environ["QWERTYOPS_HOME"] = tmp


def _fresh_app():
    """Same reasoning as test_api.py's helper: app.api wires up its
    middleware and /mcp mount at import time, and the mounted MCP app's
    session manager can only run() once per instance -- so both modules
    get reloaded for a clean app per test."""
    from app import mcp_server as mcp_module
    importlib.reload(mcp_module)
    from app import api as api_module
    importlib.reload(api_module)
    return api_module.app


@pytest.fixture
def client():
    os.environ.pop("QWERTYOPS_API_KEY", None)
    with TestClient(_fresh_app()) as c:
        yield c


@pytest.fixture
def seeded(client):
    """A client with one idea, one project (with a task) and one lead --
    enough that every /ui/ page's real (non-empty) branch renders, not
    just its empty state."""
    idea = client.post("/ideas", json={
        "title": "POS for kiosks", "est_cost_kes": 80000, "est_revenue_year1_kes": 400000,
        "market_signal": 9, "strategic_fit": 8, "technical_fit": 8,
    }).json()
    project = client.post("/projects", json={"name": "Site rebuild", "client_name": "Acme"}).json()
    client.post(f"/projects/{project['id']}/status", json={"status": "Active"})
    client.post(f"/projects/{project['id']}/tasks", json={"title": "Deploy"})
    client.post("/leads", json={"name": "Kamau Ltd", "source": "referral", "interest": "inventory"})
    client.post("/approvals", json={
        "kind": "test", "summary": "Approve email to Acme", "diff": "+ hello",
        "apply_fn": "set_idea_status", "apply_args": {"idea_id": idea["id"], "status": "Researching"},
    })
    client.post("/chat", json={"message": "what's blocking the rebuild?"})
    return client, idea, project


@pytest.mark.parametrize("path", [
    "/", "/ui/ideas", "/ui/projects", "/ui/pipeline", "/ui/finance",
    "/ui/approvals", "/ui/agent", "/ui/settings", "/ui/clients", "/ui/career", "/ui/lab",
    "/ui/capture", "/login",
])
def test_every_ui_page_renders(seeded, path):
    client, _idea, _project = seeded
    resp = client.get(path)
    assert resp.status_code == 200
    assert "text/html" in resp.headers["content-type"]


def test_idea_detail_renders(seeded):
    client, idea, _project = seeded
    resp = client.get(f"/ui/ideas/{idea['id']}")
    assert resp.status_code == 200
    assert idea["title"] in resp.text


def test_idea_detail_404s_for_unknown_id(client):
    assert client.get("/ui/ideas/nope").status_code == 404


def test_project_detail_renders_with_task(seeded):
    client, _idea, project = seeded
    resp = client.get(f"/ui/projects/{project['id']}")
    assert resp.status_code == 200
    assert "Deploy" in resp.text


def test_agent_conversation_view_renders(seeded):
    client, _idea, _project = seeded
    conv_id = client.get("/chat").json()[0]["id"]
    resp = client.get(f"/ui/agent?conversation_id={conv_id}")
    assert resp.status_code == 200


def test_every_page_carries_the_mobile_tab_bar(seeded):
    """The five-tab bottom nav (Today/Approve/Capture/Finance/Career) from
    design/screens/MobileToday.dc.html lives in base.html, so every page
    that extends it should carry it -- this is the simplest signal that
    the shared layout wasn't bypassed somewhere."""
    client, _idea, _project = seeded
    resp = client.get("/ui/ideas")
    assert 'class="tabbar"' in resp.text
    for label in ["Today", "Approve", "Capture", "Finance", "Career"]:
        assert label in resp.text


def test_capture_idea_creates_a_real_idea(client):
    resp = client.post("/ideas", json={"title": "Captured from phone"})
    assert resp.status_code == 200
    ideas = client.get("/ideas").json()
    assert any(i["title"] == "Captured from phone" for i in ideas)


def test_capture_note_creates_a_real_note_and_lists_it(client):
    resp = client.post("/notes", json={"title": "Idea for the interview", "body": "mention the Daraja work"})
    assert resp.status_code == 200
    notes = client.get("/notes").json()
    assert any(n["title"] == "Idea for the interview" for n in notes)

    page = client.get("/ui/notes")
    assert page.status_code == 200
    assert "Idea for the interview" in page.text
    assert "mention the Daraja work" in page.text


def test_capture_page_offers_a_real_note_form_not_a_disabled_button(client):
    resp = client.get("/ui/capture")
    assert resp.status_code == 200
    assert 'id="capture-note"' in resp.text
    assert 'data-kind="note" disabled' not in resp.text


def test_logging_time_against_a_task_rolls_up_on_the_project_page(seeded):
    client, _idea, project = seeded
    task_id = project["tasks"][0]["id"] if project.get("tasks") else None
    if not task_id:
        task_id = client.post(f"/projects/{project['id']}/tasks", json={"title": "Ship it"}).json()["id"]

    resp = client.post(f"/tasks/{task_id}/time", json={"minutes": 90, "note": "deploy + smoke test"})
    assert resp.status_code == 200
    assert resp.json()["minutes"] == 90

    page = client.get(f"/ui/projects/{project['id']}")
    assert page.status_code == 200
    assert "1.5h logged" in page.text


def test_clients_page_falls_back_honestly_when_itflow_is_not_configured(seeded):
    """ITFLOW_BASE_URL/ITFLOW_API_KEY are unset in the test environment --
    the Clients screen should say so plainly rather than pretending to
    have real client data."""
    client, _idea, _project = seeded
    resp = client.get("/ui/clients")
    assert resp.status_code == 200
    assert "ITFLOW_BASE_URL" in resp.text or "not wired" in resp.text.lower()


def test_career_page_falls_back_honestly_when_jobpipe_is_not_configured(seeded):
    """JOBPIPE_HOME is unset in the test environment -- same honest-stub
    rule as Clients/ITFlow."""
    client, _idea, _project = seeded
    os.environ.pop("JOBPIPE_HOME", None)
    resp = client.get("/ui/career")
    assert resp.status_code == 200
    assert "JOBPIPE_HOME" in resp.text


def test_career_page_shows_real_jobpipe_data_when_configured(seeded):
    """Point JOBPIPE_HOME at a real (freshly-initialized, empty) jobpipe
    data directory and confirm the Career screen reads it for real,
    rather than only ever exercising the stub path."""
    client, _idea, _project = seeded
    jobpipe_api = pytest.importorskip("jobpipe.api")
    home = tempfile.mkdtemp()
    jp = jobpipe_api.JobPipe(home)
    jp.store.put("applications", "test-role", {
        "role": "Senior Backend Engineer", "company": "Acme Corp",
        "status": "Interview", "approval": "approved", "fitScore": 82,
    })
    os.environ["JOBPIPE_HOME"] = home
    try:
        resp = client.get("/ui/career")
        assert resp.status_code == 200
        assert "Senior Backend Engineer" in resp.text
        assert "Acme Corp" in resp.text
    finally:
        os.environ.pop("JOBPIPE_HOME", None)


def test_lab_page_falls_back_honestly_when_kinectsuite_is_not_configured(seeded):
    """KINECTSUITE_API_URL is unset in the test environment -- same
    honest-stub rule as Clients/ITFlow and Career/jobpipe."""
    client, _idea, _project = seeded
    os.environ.pop("KINECTSUITE_API_URL", None)
    resp = client.get("/ui/lab")
    assert resp.status_code == 200
    assert "KINECTSUITE_API_URL" in resp.text


def test_lab_page_shows_real_status_when_kinectsuite_is_configured(seeded):
    """Point KINECTSUITE_API_URL at a tiny local HTTP server standing in
    for KinectSuite's real /api/status endpoint and confirm the Lab
    screen reads it for real, rather than only ever exercising the stub
    path. Uses the stdlib's http.server (no mocking library in this
    project) so the request actually goes over the network, same as it
    would to the real KinectSuite API."""
    import json
    import threading
    from http.server import BaseHTTPRequestHandler, HTTPServer

    client, _idea, _project = seeded

    class _Handler(BaseHTTPRequestHandler):
        def do_GET(self):
            assert self.path == "/api/status"
            body = json.dumps({"sensorConnected": True, "eventBusRunning": True}).encode()
            self.send_response(200)
            self.send_header("Content-Type", "application/json")
            self.send_header("Content-Length", str(len(body)))
            self.end_headers()
            self.wfile.write(body)

        def log_message(self, *args):  # quiet test output
            pass

    server = HTTPServer(("127.0.0.1", 0), _Handler)
    thread = threading.Thread(target=server.serve_forever, daemon=True)
    thread.start()
    os.environ["KINECTSUITE_API_URL"] = f"http://127.0.0.1:{server.server_port}"
    try:
        resp = client.get("/ui/lab")
        assert resp.status_code == 200
        assert "Connected" in resp.text
        assert "Running" in resp.text
        assert "Kin" in resp.text and "Pulse" in resp.text
    finally:
        os.environ.pop("KINECTSUITE_API_URL", None)
        server.shutdown()
        thread.join(timeout=2)


# ----------------------------------------------------------- login flow ----

@pytest.fixture
def auth_client():
    os.environ["QWERTYOPS_API_KEY"] = "test-secret-key"
    try:
        with TestClient(_fresh_app()) as c:
            yield c
    finally:
        os.environ.pop("QWERTYOPS_API_KEY", None)


def test_browser_style_request_without_a_key_is_sent_to_login(auth_client):
    resp = auth_client.get("/", headers={"Accept": "text/html"}, follow_redirects=False)
    assert resp.status_code == 303
    assert resp.headers["location"].startswith("/login")


def test_json_request_without_a_key_still_gets_a_plain_401(auth_client):
    resp = auth_client.get("/ideas", headers={"Accept": "application/json"})
    assert resp.status_code == 401


def test_wrong_key_at_login_is_rejected_without_a_cookie(auth_client):
    resp = auth_client.post("/login", data={"key": "nope", "next": "/"}, follow_redirects=False)
    assert resp.status_code == 303
    assert "login" in resp.headers["location"]
    assert "qwerty_ops_key" not in resp.cookies


def test_right_key_at_login_sets_a_cookie_that_unlocks_the_ui(auth_client):
    resp = auth_client.post("/login", data={"key": "test-secret-key", "next": "/"}, follow_redirects=False)
    assert resp.status_code == 303
    assert auth_client.cookies.get("qwerty_ops_key") == "test-secret-key"

    page = auth_client.get("/")
    assert page.status_code == 200

    # The same cookie, sent automatically on a same-origin fetch() from the
    # UI's own JS, also satisfies the REST API -- no separate header needed.
    created = auth_client.post("/ideas", json={"title": "via cookie"})
    assert created.status_code == 200
