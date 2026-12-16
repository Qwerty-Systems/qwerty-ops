#!/usr/bin/env python3
"""Run this on your home PC, not on Linode.

Pulls jobs from the Redis queue (pushed by qwerty-ops on Linode via
app.queue.push_job) and runs them against whatever's local: Ollama for
model calls today, KinectSuite or anything else later. Nothing here
listens for inbound connections — it only makes outbound calls to Redis
and to localhost services, so no port needs opening at home.

Usage:
    export REDIS_URL=redis://<how you reach Linode's redis>:6379/0
    export OLLAMA_BASE_URL=http://127.0.0.1:11434   # default
    python3 scripts/home_worker.py
"""
from __future__ import annotations

import json
import os
import sys
import time

sys.path.insert(0, os.path.join(os.path.dirname(__file__), ".."))

from app import queue  # noqa: E402

try:
    import httpx
except ImportError:  # pragma: no cover
    httpx = None


def handle_ping(args: dict) -> dict:
    """Round-trip test: confirms the worker is alive and reachable."""
    return {"pong": True, "echo": args}


def handle_ollama_chat(args: dict) -> dict:
    """Call a local Ollama model. args: {"model", "messages": [...]}."""
    if httpx is None:
        raise RuntimeError("httpx not installed on the worker")
    base_url = os.environ.get("OLLAMA_BASE_URL", "http://127.0.0.1:11434")
    model = args.get("model") or os.environ.get("OLLAMA_MODEL", "llama3.1")
    messages = args.get("messages") or []
    resp = httpx.post(
        f"{base_url}/api/chat",
        json={"model": model, "messages": messages, "stream": False},
        timeout=120,
    )
    resp.raise_for_status()
    data = resp.json()
    return {"message": data.get("message", {}), "model": model}


HANDLERS = {
    "ping": handle_ping,
    "ollama_chat": handle_ollama_chat,
}


def run_once(timeout_seconds: int = 5) -> bool:
    job = queue.pop_job(timeout_seconds=timeout_seconds)
    if job is None:
        return False
    handler = HANDLERS.get(job["kind"])
    if handler is None:
        queue.put_result(job["id"], job["kind"], ok=False, error=f"no handler for kind={job['kind']!r}")
        return True
    try:
        result = handler(job.get("args", {}))
        queue.put_result(job["id"], job["kind"], ok=True, result=result)
    except Exception as exc:  # noqa: BLE001 - report every failure back, never crash the loop
        queue.put_result(job["id"], job["kind"], ok=False, error=str(exc))
    return True


def main() -> None:
    print(f"home_worker: listening on {queue._redis_url()}", flush=True)
    while True:
        try:
            worked = run_once()
            if not worked:
                continue  # blpop timed out, just loop (keeps Ctrl-C responsive)
        except KeyboardInterrupt:
            print("home_worker: stopping", flush=True)
            return
        except Exception as exc:  # noqa: BLE001 - never let a bad job kill the worker
            print(f"home_worker: loop error: {exc}", flush=True)
            time.sleep(2)


if __name__ == "__main__":
    main()
