"""Exercises the Redis-backed home-job queue end to end. Skips cleanly if
no Redis is reachable (CI/dev boxes without one installed)."""
import pytest

redis = pytest.importorskip("redis")

from app import queue  # noqa: E402


def _redis_available() -> bool:
    try:
        queue._client().ping()
        return True
    except Exception:
        return False


pytestmark = pytest.mark.skipif(not _redis_available(), reason="no Redis reachable")


def test_push_pop_roundtrip():
    before = queue.queue_depth()
    job = queue.push_job("ping", {"hello": "world"})
    assert job["kind"] == "ping"
    assert queue.queue_depth() == before + 1

    popped = queue.pop_job(timeout_seconds=2)
    assert popped["id"] == job["id"]
    assert popped["args"] == {"hello": "world"}


def test_result_roundtrip():
    job = queue.push_job("ping", {})
    queue.pop_job(timeout_seconds=2)
    assert queue.get_result(job["id"]) is None

    queue.put_result(job["id"], "ping", ok=True, result={"pong": True})
    result = queue.get_result(job["id"])
    assert result["ok"] is True
    assert result["result"] == {"pong": True}


def test_pop_times_out_when_empty():
    # Drain whatever's left so this test is deterministic.
    while queue.pop_job(timeout_seconds=1) is not None:
        pass
    assert queue.pop_job(timeout_seconds=1) is None
