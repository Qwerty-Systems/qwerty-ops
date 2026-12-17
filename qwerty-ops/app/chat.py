"""The Agent chat surface: a simple chat UI over qwerty-ops' own data.

This isn't a second agent competing with Hermes/Claude Desktop (the
design spec's actual agent, running wherever the model inference is) —
it's a lightweight fallback for when you're not at that agent: a browser
chat that answers using your home Ollama model, reached the same way
everything else here reaches home compute — through the Redis job queue
and scripts/home_worker.py (see queue.py). Nothing here calls a cloud
LLM.

A reply is generated in three steps:
1. A naive keyword search across ideas/projects/leads (and a finance
   summary, if the question looks finance-shaped) builds a CONTEXT block
   and a list of source citations — good enough for a first pass; a real
   embeddings search is a follow-up once there's enough data to need one.
2. The question, that context, and recent conversation history are sent
   as an 'ollama_chat' job.
3. Replies are resolved lazily: a message starts 'pending' with no
   content, and whenever the conversation is next read, any pending
   message is checked against the job queue and filled in if the home
   worker has answered (or marked 'error' if the job came back failed).
"""
from __future__ import annotations

import json
import re
from typing import Optional

from sqlalchemy import text

from . import finance
from . import queue as job_queue
from .models import ENGINE, _row, _rows, new_id, now

SYSTEM_PROMPT = (
    "You are the Qwerty Ops assistant: a concise, helpful assistant for "
    "Cornelius's (roku's) business, Qwerty Systems, across ideas, projects, "
    "leads, finance (M-Pesa via sms_stat), and approvals. Use the CONTEXT "
    "block below if it's relevant to the question; if nothing in it "
    "applies, say so plainly and answer from general knowledge instead of "
    "inventing platform data. Keep answers short and direct."
)

_WORD_RE = re.compile(r"[a-zA-Z0-9]{3,}")

_FINANCE_WORDS = {
    "finance", "mpesa", "m-pesa", "money", "spend", "spent", "income",
    "expense", "expenses", "transaction", "transactions", "paybill",
    "kes", "shillings", "cash",
}


def create_conversation(title: str = "") -> dict:
    cid = new_id("conv")
    t = now()
    with ENGINE.begin() as c:
        c.execute(
            text("INSERT INTO conversations (id, title, created_at, updated_at) "
                 "VALUES (:id, :title, :created_at, :updated_at)"),
            {"id": cid, "title": title, "created_at": t, "updated_at": t},
        )
    return get_conversation(cid)


def list_conversations() -> list[dict]:
    with ENGINE.connect() as c:
        return _rows(c.execute(text("SELECT * FROM conversations ORDER BY updated_at DESC")))


def _touch_conversation(conversation_id: str) -> None:
    with ENGINE.begin() as c:
        c.execute(text("UPDATE conversations SET updated_at=:t WHERE id=:id"),
                  {"t": now(), "id": conversation_id})


def _enrich_message(row: Optional[dict]) -> Optional[dict]:
    if not row:
        return None
    try:
        row["sources"] = json.loads(row["sources"]) if row["sources"] else []
    except (TypeError, ValueError):
        pass
    return row


def get_message(message_id: str) -> Optional[dict]:
    with ENGINE.connect() as c:
        return _enrich_message(
            _row(c.execute(text("SELECT * FROM chat_messages WHERE id=:id"), {"id": message_id}))
        )


def _insert_message(
    conversation_id: str, role: str, content: str,
    sources: Optional[list] = None, status: str = "complete", job_id: Optional[str] = None,
) -> dict:
    mid = new_id("msg")
    t = now()
    with ENGINE.begin() as c:
        c.execute(
            text("""INSERT INTO chat_messages
               (id, conversation_id, role, content, sources, status, job_id, created_at)
               VALUES (:id, :conversation_id, :role, :content, :sources, :status, :job_id, :created_at)"""),
            {"id": mid, "conversation_id": conversation_id, "role": role, "content": content,
             "sources": json.dumps(sources or []), "status": status, "job_id": job_id, "created_at": t},
        )
    return get_message(mid)


def _list_messages(conversation_id: str) -> list[dict]:
    with ENGINE.connect() as c:
        rows = _rows(c.execute(
            text("SELECT * FROM chat_messages WHERE conversation_id=:id ORDER BY created_at"),
            {"id": conversation_id},
        ))
    return [_enrich_message(r) for r in rows]


def _gather_context(query: str, limit_per_kind: int = 3) -> tuple[str, list[dict]]:
    """Naive keyword search across ideas/projects/leads, plus a finance
    summary when the question looks finance-related. Good enough for a
    first pass over a small platform; swap for real retrieval once
    there's enough data that keyword matching starts missing things."""
    words = [w.lower() for w in _WORD_RE.findall(query)]
    sources: list[dict] = []
    blocks: list[str] = []

    def _matches(*fields) -> bool:
        haystack = " ".join(str(f or "") for f in fields).lower()
        return any(w in haystack for w in words)

    def _count(entity: str) -> int:
        return len([s for s in sources if s["entity"] == entity])

    if words:
        with ENGINE.connect() as c:
            ideas = _rows(c.execute(text("SELECT * FROM ideas ORDER BY updated_at DESC LIMIT 200")))
            projects = _rows(c.execute(text("SELECT * FROM projects ORDER BY updated_at DESC LIMIT 200")))
            leads = _rows(c.execute(text("SELECT * FROM leads ORDER BY updated_at DESC LIMIT 200")))

        for i in ideas:
            if _count("idea") >= limit_per_kind:
                break
            if _matches(i["title"], i["description"], i["notes"]):
                sources.append({"entity": "idea", "id": i["id"], "title": i["title"],
                                 "snippet": (i["description"] or i["notes"] or "")[:160]})
                blocks.append(
                    f"- Idea \"{i['title']}\" ({i['status']}, viability {i['viability_verdict']}): "
                    f"{(i['description'] or '')[:200]}"
                )

        for p in projects:
            if _count("project") >= limit_per_kind:
                break
            if _matches(p["name"], p["notes"], p["client_name"]):
                sources.append({"entity": "project", "id": p["id"], "title": p["name"],
                                 "snippet": (p["notes"] or "")[:160]})
                blocks.append(
                    f"- Project \"{p['name']}\" ({p['status']}) for "
                    f"{p['client_name'] or 'no client set'}: {(p['notes'] or '')[:200]}"
                )

        for l in leads:
            if _count("lead") >= limit_per_kind:
                break
            if _matches(l["name"], l["interest"], l["notes"]):
                sources.append({"entity": "lead", "id": l["id"], "title": l["name"],
                                 "snippet": (l["interest"] or "")[:160]})
                blocks.append(f"- Lead \"{l['name']}\" ({l['status']}), interest: {(l['interest'] or '')[:200]}")

    if _FINANCE_WORDS & set(words):
        s = finance.summary(months=3)
        sources.append({
            "entity": "finance_summary", "id": "finance_summary",
            "title": "Finance summary (last 3 months)",
            "snippet": f"in={s['total_in']} out={s['total_out']} net={s['net']}",
        })
        top_categories = ", ".join(c["category"] for c in s["by_category"][:5]) or "none yet"
        blocks.append(
            f"- Finance (last 3 months): in={s['total_in']} KES, out={s['total_out']} KES, "
            f"net={s['net']} KES, fees={s['total_fees']} KES, top categories: {top_categories}"
        )

    context_text = "\n".join(blocks) if blocks else "(no matching records found)"
    return context_text, sources


def send_message(conversation_id: Optional[str], content: str, ollama_model: Optional[str] = None) -> dict:
    """Store a user message, build context + source citations, and queue
    the reply as a home job. The assistant message starts 'pending' with
    no content — read the conversation again (get_conversation) to
    resolve it once the home worker (scripts/home_worker.py) has
    answered; if none is running, it just stays pending."""
    if conversation_id:
        conv = get_conversation(conversation_id)
        if not conv:
            raise ValueError(f"conversation {conversation_id!r} not found")
    else:
        conv = create_conversation(title=content[:60])
        conversation_id = conv["id"]

    user_message = _insert_message(conversation_id, "user", content)

    context_text, sources = _gather_context(content)
    history = [m for m in conv["messages"] if m["status"] == "complete"][-10:]
    messages = [{"role": "system", "content": f"{SYSTEM_PROMPT}\n\nCONTEXT:\n{context_text}"}]
    messages += [{"role": m["role"], "content": m["content"]} for m in history]
    messages.append({"role": "user", "content": content})

    args: dict = {"messages": messages}
    if ollama_model:
        args["model"] = ollama_model
    job = job_queue.push_job("ollama_chat", args)

    assistant_message = _insert_message(
        conversation_id, "assistant", "", sources=sources, status="pending", job_id=job["id"],
    )
    _touch_conversation(conversation_id)
    return {
        "conversation_id": conversation_id,
        "user_message": user_message,
        "assistant_message": assistant_message,
    }


def _resolve_pending(messages: list[dict]) -> list[dict]:
    for m in messages:
        if m["status"] != "pending" or not m["job_id"]:
            continue
        result = job_queue.get_result(m["job_id"])
        if result is None:
            continue  # still waiting on the home worker

        if result.get("ok"):
            reply = result.get("result") or {}
            msg = reply.get("message")
            content = msg.get("content") if isinstance(msg, dict) else (reply.get("content") or str(reply))
            new_status = "complete"
        else:
            content = f"(the home worker couldn't answer: {result.get('error') or 'unknown error'})"
            new_status = "error"

        with ENGINE.begin() as c:
            c.execute(
                text("UPDATE chat_messages SET content=:content, status=:status WHERE id=:id"),
                {"content": content, "status": new_status, "id": m["id"]},
            )
        m["content"], m["status"] = content, new_status
    return messages


def get_conversation(conversation_id: str) -> Optional[dict]:
    with ENGINE.connect() as c:
        row = _row(c.execute(text("SELECT * FROM conversations WHERE id=:id"), {"id": conversation_id}))
    if not row:
        return None
    row["messages"] = _resolve_pending(_list_messages(conversation_id))
    return row
