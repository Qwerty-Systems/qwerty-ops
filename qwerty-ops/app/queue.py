"""A small Redis-backed job queue for home-PC work.

The web side (Linode) pushes jobs; the home worker (home_worker.py, run on
your own machine) pulls them. This is the "worker pulls, nothing listens
at home" pattern from the design spec: your home PC makes an outbound
connection to Redis (directly on your LAN, or through the Cloudflare
Tunnel/Redis's own TLS if you expose it), so nothing needs an open inbound
port at home.

Job shape (JSON): {"id", "kind", "args": {...}, "created_at"}
Result shape (JSON): {"id", "kind", "ok", "result" | "error", "finished_at"}
"""
from __future__ import annotations

import json
import os
import time
import uuid
from typing import Optional

import redis

JOBS_KEY = "qwerty:jobs"
RESULTS_PREFIX = "qwerty:result:"
RESULT_TTL_SECONDS = 7 * 24 * 3600  # a week — long enough to be picked up


def _redis_url() -> str:
    return os.environ.get("REDIS_URL", "redis://localhost:6379/0")


def _client() -> redis.Redis:
    return redis.from_url(_redis_url(), decode_responses=True)


def push_job(kind: str, args: Optional[dict] = None) -> dict:
    """Enqueue a job for the home worker. Returns the job record,
    including its id — poll get_result(id) for the outcome."""
    job = {
        "id": f"job_{uuid.uuid4().hex[:10]}",
        "kind": kind,
        "args": args or {},
        "created_at": time.time(),
    }
    _client().rpush(JOBS_KEY, json.dumps(job))
    return job


def pop_job(timeout_seconds: int = 5) -> Optional[dict]:
    """Blocking pop for the worker side. Returns None on timeout."""
    item = _client().blpop([JOBS_KEY], timeout=timeout_seconds)
    if item is None:
        return None
    _key, raw = item
    return json.loads(raw)


def queue_depth() -> int:
    return _client().llen(JOBS_KEY)


def put_result(job_id: str, kind: str, ok: bool, result=None, error: str = "") -> None:
    payload = {
        "id": job_id, "kind": kind, "ok": ok,
        "result": result, "error": error,
        "finished_at": time.time(),
    }
    c = _client()
    c.set(f"{RESULTS_PREFIX}{job_id}", json.dumps(payload), ex=RESULT_TTL_SECONDS)


def get_result(job_id: str) -> Optional[dict]:
    raw = _client().get(f"{RESULTS_PREFIX}{job_id}")
    return json.loads(raw) if raw else None
