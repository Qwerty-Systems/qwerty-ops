"""Draft answers to application form questions without inventing anything.

Order of sources: recorded candidate facts -> direct profile fields -> answer bank.
Questions about salary, notice, visas and the like are never guessed: they come
back with `needs_candidate=True` until the person records the fact.
"""

from __future__ import annotations

import re

from .profile import FACT_KEYS, years_of_experience

SENSITIVE = [
    (r"current (salary|compensation|ctc|pay)", "current_salary"),
    (r"salary|compensation|expected pay|pay expectation|desired pay|remuneration|ctc", "salary_expectation"),
    (r"hourly|daily rate|\brate\b", "hourly_rate"),
    (r"notice", "notice_period"),
    (r"visa|sponsor|work authori[sz]|right to work|work permit|eligib\w* to work|citizenship", "work_authorisation"),
    (r"relocat", "relocation"),
    (r"start date|when can you start|availability|available to start|hours per week|hours a week", "availability"),
    (r"referee|reference", "references"),
    (r"ai (coding )?tools?|copilot|chatgpt|cursor|ai-assisted|ai assisted", "ai_tools"),
    (r"\bllm|generative ai|genai|large language", "llm_features"),
    (r"incident|outage|post-?mortem|went wrong|production (bug|issue)", "incident_story"),
    (r"design(ed)? .*from scratch|system you designed|architecture decision", "design_story"),
    (r"gender|ethnicity|race|disability|veteran|pronoun", "gender_or_demographics"),
]

STOP = set("a an the of to and or in on for with your you do have are is what how why which please describe "
           "tell us about any this that be can will our we it as at by from".split())


def _tokens(text: str) -> set[str]:
    return {w for w in re.findall(r"[a-z0-9+#]+", text.lower()) if w not in STOP and len(w) > 1}


def _direct(question: str, profile: dict) -> str | None:
    q = question.lower()
    links = profile.get("links") or {}
    if re.search(r"\b(e-?mail)\b", q):
        return profile.get("email")
    if re.search(r"\b(phone|mobile number|telephone|whatsapp)\b", q):
        return profile.get("phone")
    if re.search(r"\b(full name|first and last name|your name|^name)\b", q):
        return profile.get("name")
    if "linkedin" in q:
        return links.get("linkedin")
    if "github" in q and "portfolio" not in q:
        return links.get("github")
    if re.search(r"portfolio|website|personal site", q):
        parts = [links.get("portfolio"), links.get("github")]
        return " and ".join(p for p in parts if p) or None
    if re.search(r"years of (professional |relevant )?experience|how many years", q):
        return f"{years_of_experience(profile)} years (professional since {profile.get('career_start', '')})."
    if re.search(r"where are you (based|located)|current location|country of residence|\blocation\b|time ?zone", q):
        return f"{profile.get('location', '')} ({profile.get('timezone', '')})."
    if re.search(r"languages? (do you )?speak|spoken languages", q):
        return ", ".join(profile.get("languages") or [])
    if re.search(r"education|degree|university|qualification", q):
        edu = [f"{e['title']}, {e['institution']}" for e in profile.get("education") or []]
        edu += [f"Certificate: {c['title']}, {c['institution']}" for c in profile.get("certifications") or []]
        return "; ".join(edu) or None
    return None


def match_bank(question: str, bank: list[dict], threshold: float = 0.34) -> tuple[dict | None, float]:
    """Best answer-bank entry by token overlap (question and tags)."""
    q = _tokens(question)
    best, best_score = None, 0.0
    for entry in bank:
        target = _tokens(f"{entry.get('question', '')} {entry.get('tags', '')}")
        if not q or not target:
            continue
        score = len(q & target) / min(len(q), len(target))
        if score > best_score:
            best, best_score = entry, score
    return (best, best_score) if best_score >= threshold else (None, best_score)


def draft_answer(question: str, profile: dict, bank: list[dict]) -> dict:
    facts = profile.get("facts") or {}
    for pattern, key in SENSITIVE:
        if re.search(pattern, question, re.I):
            if facts.get(key):
                return {"q": question, "a": facts[key], "source": f"fact:{key}", "needs_candidate": False}
            return {"q": question, "a": "", "source": f"fact:{key}", "needs_candidate": True,
                    "ask": FACT_KEYS.get(key, key)}
    direct = _direct(question, profile)
    if direct:
        return {"q": question, "a": direct, "source": "profile", "needs_candidate": False}
    entry, score = match_bank(question, bank)
    if entry:
        return {"q": question, "a": entry["answer"], "source": f"answer-bank:{entry.get('id', '')}",
                "needs_candidate": False, "confidence": round(score, 2)}
    return {"q": question, "a": "", "source": "none", "needs_candidate": True,
            "ask": "No matching fact or answer on record. Draft one from the profile (then run review) or ask the candidate."}


def split_questions(text: str) -> list[str]:
    """Turn a pasted form into question lines (drops blanks and obvious UI noise)."""
    noise = re.compile(r"^(required|submit|next|back|clear form|\*|your answer|choose|other:?)$", re.I)
    out = []
    for line in (text or "").splitlines():
        line = line.strip(" \t*")
        if len(line) < 3 or noise.match(line):
            continue
        out.append(line)
    return out
