import os
import tempfile

import pytest

redis = pytest.importorskip("redis")

tmp = tempfile.mkdtemp()
os.environ["QWERTYOPS_HOME"] = tmp

from app import chat  # noqa: E402
from app import models  # noqa: E402
from app import queue as job_queue  # noqa: E402

models.init_db()


def _redis_available() -> bool:
    try:
        job_queue._client().ping()
        return True
    except Exception:
        return False


pytestmark = pytest.mark.skipif(not _redis_available(), reason="no Redis reachable")


@pytest.fixture(autouse=True)
def _drain_job_queue():
    """send_message pushes real jobs onto the shared Redis queue but
    nothing here pops them (that's the worker's job) — drain them after
    each test so they don't bleed into test_queue.py's own assertions
    about queue depth / pop ordering when both share one Redis."""
    yield
    job_queue._client().delete(job_queue.JOBS_KEY)


def test_send_message_starts_a_conversation_pending():
    result = chat.send_message(None, "What's my net M-Pesa position this month?")
    assert result["user_message"]["content"].startswith("What's my net")
    assert result["assistant_message"]["status"] == "pending"
    assert result["assistant_message"]["job_id"]

    conv = chat.get_conversation(result["conversation_id"])
    assert conv["id"] == result["conversation_id"]
    assert len(conv["messages"]) == 2
    # no worker is running in this test, so it should still be pending
    assert conv["messages"][-1]["status"] == "pending"


def test_reply_resolves_once_the_job_queue_has_a_result():
    result = chat.send_message(None, "hello there")
    job_id = result["assistant_message"]["job_id"]

    # simulate a home worker having answered
    job_queue.put_result(
        job_id, "ollama_chat", ok=True,
        result={"message": {"role": "assistant", "content": "Hi! How can I help?"}, "model": "llama3.1"},
    )

    conv = chat.get_conversation(result["conversation_id"])
    reply = conv["messages"][-1]
    assert reply["status"] == "complete"
    assert reply["content"] == "Hi! How can I help?"


def test_failed_job_resolves_to_an_error_message():
    result = chat.send_message(None, "ping the worker")
    job_id = result["assistant_message"]["job_id"]
    job_queue.put_result(job_id, "ollama_chat", ok=False, error="no handler for kind")

    conv = chat.get_conversation(result["conversation_id"])
    reply = conv["messages"][-1]
    assert reply["status"] == "error"
    assert "no handler for kind" in reply["content"]


def test_idea_context_is_cited_as_a_source():
    models.create_idea(models.Idea(
        title="Sacco onboarding portal", description="A self-service onboarding flow for new sacco members",
    ))
    result = chat.send_message(None, "tell me about the sacco onboarding portal idea")
    sources = result["assistant_message"]["sources"]
    assert any(s["entity"] == "idea" and "Sacco onboarding portal" in s["title"] for s in sources)


def test_finance_question_includes_a_finance_summary_source():
    result = chat.send_message(None, "how much have I spent on paybill transactions recently")
    sources = result["assistant_message"]["sources"]
    assert any(s["entity"] == "finance_summary" for s in sources)


def test_unrelated_question_has_no_matching_sources():
    result = chat.send_message(None, "xyzxyz nonmatching gibberish query term")
    sources = result["assistant_message"]["sources"]
    assert sources == [] or all(s["entity"] != "idea" for s in sources)


def test_send_message_to_unknown_conversation_raises():
    try:
        chat.send_message("conv_doesnotexist", "hi")
        assert False, "expected ValueError"
    except ValueError:
        pass


def test_list_conversations_most_recent_first():
    before = len(chat.list_conversations())
    r1 = chat.send_message(None, "first conversation")
    r2 = chat.send_message(None, "second conversation")
    convs = chat.list_conversations()
    assert len(convs) == before + 2
    assert convs[0]["id"] == r2["conversation_id"]
