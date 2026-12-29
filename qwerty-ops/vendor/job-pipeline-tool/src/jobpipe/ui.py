"""`jobpipe ui`: the Job Application Hub, served locally on top of jobpipe's database.

The page is the same hub you use on claude.ai (pipeline, decisions, deadlines,
follow-ups, runs, routine, job sheets, answer bank). It talks to this small
server instead of the claude.ai database. It listens on 127.0.0.1 only, and every
API call must carry a per-session token embedded in the page, so other websites
open in your browser cannot read or change your data.

Changes you make in the page are your own decisions, so they are saved as you
make them (approve, skip, mark applied...). Nothing here submits an application.
"""

from __future__ import annotations

import json
import mimetypes
import re
import secrets
import threading
import webbrowser
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from importlib import resources
from pathlib import Path
from urllib.parse import unquote, urlparse

from .api import JobPipe
from .models import now_iso, slugify
from .store import COLLECTIONS, VersionConflict

LOCK = threading.Lock()


def _page(jp: JobPipe, token: str) -> bytes:
    html = resources.files("jobpipe").joinpath("templates/hub.html").read_text(encoding="utf-8")
    try:
        name = jp.profile.get("name", "")
    except FileNotFoundError:
        name = ""
    safe_name = re.sub(r"[<>&\"]", "", name) or "Your"
    return html.replace("__JOBPIPE_TOKEN__", token).replace("__JOBPIPE_NAME__", safe_name).encode("utf-8")


def _public(jp: JobPipe, doc: dict | None, origin: str = "") -> dict | None:
    """Strip internal fields and turn local document paths into /files/ links the browser can open."""
    if doc is None:
        return None
    out = {k: v for k, v in doc.items() if k != "_version"}
    docs_root = (jp.home / "documents").resolve().as_uri()
    if isinstance(out.get("docs"), list):
        out["docs"] = [
            {**d, "url": origin + "/files/" + d["url"][len(docs_root) + 1:]} if str(d.get("url", "")).startswith(docs_root) else d
            for d in out["docs"] if isinstance(d, dict)
        ]
    return out


def _actions(jp: JobPipe, name: str, body: dict) -> dict:
    if name == "draft":
        res = jp.draft_documents(body["id"])
        errors = res["review"]["cv"]["errors"] + res["review"]["cover"]["errors"]
        msg = "CV and cover letter drafted and fact-checked." if res["passed"] else \
            f"Drafted, but the fact check flagged {len(errors)} line(s): " + "; ".join(e["issue"] for e in errors[:3])
        if res["needs_candidate"]:
            msg += " Open questions were added under Only you can answer."
        return {"message": msg, **res}
    if name == "analyse":
        res = jp.analyse(body["id"])
        if res.get("error"):
            raise ValueError(res["error"])
        return {"message": f"Fit {res['fitScore']}/100 from {len(res['requirements'])} requirements.", **res}
    if name == "paste":
        res = jp.add_from_text(body["text"], link=body.get("link", ""))
        if not res.get("created"):
            return {"message": "That role is already in the hub.", "id": res["duplicate_of"]}
        return {"message": f"Saved and scored: fit {res['analysis'].get('fitScore', '?')}.", "id": res["id"]}
    if name == "daily":
        res = jp.daily_run()
        return {"message": res["summary"], **res}
    if name == "weekly":
        res = jp.weekly()
        msg = f"Marked {len(res['ghosted'])} role(s) Ghosted. {len(res['due'])} follow-up(s) due."
        return {"message": msg, **res}
    raise KeyError(f"unknown action {name}")


class Handler(BaseHTTPRequestHandler):
    jp: JobPipe
    token: str
    server_version = "jobpipe-ui"

    def log_message(self, fmt, *args):  # quiet by default
        pass

    def _send(self, status: int, body: bytes, ctype: str = "application/json") -> None:
        self.send_response(status)
        self.send_header("Content-Type", ctype)
        self.send_header("Content-Length", str(len(body)))
        self.send_header("Cache-Control", "no-store")
        self.send_header("X-Content-Type-Options", "nosniff")
        self.end_headers()
        self.wfile.write(body)

    def _json(self, status: int, data) -> None:
        self._send(status, json.dumps(data, ensure_ascii=False, default=str).encode("utf-8"))

    def _authorised(self) -> bool:
        host = (self.headers.get("Host") or "").split(":")[0]
        if host not in ("127.0.0.1", "localhost"):
            return False  # blocks DNS-rebinding
        return secrets.compare_digest(self.headers.get("X-Jobpipe-Token", ""), self.token)

    def _body(self) -> dict:
        length = int(self.headers.get("Content-Length") or 0)
        return json.loads(self.rfile.read(length) or b"{}") if length else {}

    def do_GET(self):  # noqa: N802
        path = urlparse(self.path).path
        if path in ("/", "/index.html"):
            host = (self.headers.get("Host") or "").split(":")[0]
            if host not in ("127.0.0.1", "localhost"):
                return self._json(403, {"error": "forbidden"})
            return self._send(200, _page(self.jp, self.token), "text/html; charset=utf-8")
        if path.startswith("/files/"):
            return self._file(unquote(path[len("/files/"):]))
        if not self._authorised():
            return self._json(403, {"error": "forbidden"})
        parts = [unquote(p) for p in path.split("/")[2:] if p]
        origin = f"http://{self.headers.get('Host')}"
        with LOCK:
            if len(parts) == 1 and parts[0] in COLLECTIONS:
                return self._json(200, [_public(self.jp, d, origin) for d in self.jp.store.list(parts[0])])
            if len(parts) == 2 and parts[0] in COLLECTIONS:
                return self._json(200, _public(self.jp, self.jp.store.get(parts[0], parts[1]), origin))
        return self._json(404, {"error": "not found"})

    def _file(self, rel: str):
        root = (self.jp.home / "documents").resolve()
        target = (root / rel).resolve()
        if root not in target.parents or not target.is_file():
            return self._json(404, {"error": "not found"})
        ctype = mimetypes.guess_type(target.name)[0] or "application/octet-stream"
        if ctype.startswith("text/") or target.suffix == ".md":
            ctype = "text/plain; charset=utf-8"
        return self._send(200, target.read_bytes(), ctype)

    def _write(self, method: str):
        if not self._authorised():
            return self._json(403, {"error": "forbidden"})
        parts = [unquote(p) for p in urlparse(self.path).path.split("/")[2:] if p]
        try:
            body = self._body()
            with LOCK:
                if method == "POST" and len(parts) == 2 and parts[0] == "actions":
                    return self._json(200, _actions(self.jp, parts[1], body))
                if not parts or parts[0] not in COLLECTIONS:
                    return self._json(404, {"error": "not found"})
                coll = parts[0]
                store = self.jp.store
                if method == "POST" and len(parts) == 1:
                    base = slugify(body.get("company", ""), body.get("role", "")) if coll == "applications" \
                        else slugify(body.get("question", "") or body.get("date", "") or "doc")[:60]
                    doc_id, n = base, 2
                    while store.get(coll, doc_id):
                        doc_id, n = f"{base}-{n}", n + 1
                    store.put(coll, doc_id, body, actor="ui", action="create")
                    return self._json(200, {"id": doc_id})
                if len(parts) != 2:
                    return self._json(404, {"error": "not found"})
                doc_id = parts[1]
                if method == "PUT":
                    store.put(coll, doc_id, body, actor="ui")
                elif method == "PATCH":
                    if store.get(coll, doc_id) is None:
                        return self._json(404, {"error": "not found"})
                    fields = {k: v for k, v in body.items() if k not in ("id", "_version")}
                    if coll == "applications":
                        fields.setdefault("updatedAt", now_iso())
                        if "approval" in fields:
                            action = f"approval:{fields['approval'] or 'cleared'}"
                        elif "status" in fields:
                            action = f"status:{fields['status']}"
                        else:
                            action = "update"
                    else:
                        action = "update"
                    store.update(coll, doc_id, fields, actor="ui", action=action)
                elif method == "DELETE":
                    store.delete(coll, doc_id, actor="ui")
                return self._json(200, {"ok": True})
        except (KeyError, ValueError, VersionConflict) as exc:
            return self._json(400, {"error": str(exc.args[0]) if exc.args else str(exc)})
        except PermissionError as exc:
            return self._json(403, {"error": str(exc)})

    def do_POST(self):  # noqa: N802
        self._write("POST")

    def do_PUT(self):  # noqa: N802
        self._write("PUT")

    def do_PATCH(self):  # noqa: N802
        self._write("PATCH")

    def do_DELETE(self):  # noqa: N802
        self._write("DELETE")


def make_server(jp: JobPipe, port: int = 8766, token: str | None = None) -> ThreadingHTTPServer:
    handler = type("BoundHandler", (Handler,), {"jp": jp, "token": token or secrets.token_urlsafe(24)})
    return ThreadingHTTPServer(("127.0.0.1", port), handler)


def serve(home: str | Path | None = None, port: int = 8766, open_browser: bool = True) -> None:
    jp = JobPipe(home)
    server = make_server(jp, port)
    url = f"http://127.0.0.1:{server.server_address[1]}/"
    print(f"Job Application Hub running at {url}  (Ctrl+C to stop)")
    if open_browser:
        threading.Timer(0.5, lambda: webbrowser.open(url)).start()
    try:
        server.serve_forever()
    except KeyboardInterrupt:
        pass
    finally:
        server.server_close()
