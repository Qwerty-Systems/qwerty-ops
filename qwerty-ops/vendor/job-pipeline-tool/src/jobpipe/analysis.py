"""Analyst: read a listing, extract requirements, score fit 0-100 against the profile.

This is a transparent heuristic so the pipeline works offline. An AI agent can
(and should) refine the result and write its own requirements and notes back
with `update_application`; the score breakdown shows exactly how it was built.
"""

from __future__ import annotations

import re

from .profile import years_of_experience
from .skills import NEAREST, find_skills, profile_skills

REQUIREMENT_CUES = re.compile(
    r"\b(experience|experienced|proficien|knowledge|familiar|expertise|skills?|years?|must|"
    r"required|requirements?|ability|strong|solid|hands-on|background|degree|understanding|"
    r"comfortable|you have|you bring|you are|you'll need|we're looking)\b",
    re.IGNORECASE,
)
NICE_CUES = re.compile(r"\b(nice to have|bonus|preferred|a plus|plus if|ideally|desirable|advantage)\b", re.I)
HEADER_REQUIRED = re.compile(r"(requirements|qualifications|what you('ll)? (need|bring)|about you|must have|you have|who you are)", re.I)
HEADER_NICE = re.compile(r"(nice to have|bonus|preferred|good to have|extra credit)", re.I)
BULLET = re.compile(r"^\s*(?:[-*•▪◦·]|\d+[.)])\s+")
YEARS = re.compile(r"(\d{1,2})\s*\+?\s*(?:-|to)?\s*(?:\d{1,2}\s*)?(?:years|yrs)", re.I)
SENIOR = re.compile(r"\b(senior|sr\.?|staff|lead|principal|head|architect|manager|cto|director)\b", re.I)
JUNIOR = re.compile(r"\b(junior|jr\.?|intern|internship|graduate|entry[- ]level|trainee)\b", re.I)

QUESTION_PATTERNS = [
    (re.compile(r"\b(salary|compensation|pay range|expected pay|rate)\b", re.I), "salary_expectation",
     "Salary expectation for this role"),
    (re.compile(r"\b(visa|sponsorship|work authori[sz]ation|right to work|work permit|eligible to work)\b", re.I),
     "work_authorisation", "Work authorisation for this role's location"),
    (re.compile(r"\b(relocat\w*|on-?site in|must be based in|office in)\b", re.I), "relocation",
     "Willingness to relocate or work on site as the listing requires"),
    (re.compile(r"\b(notice period|start date|immediate(ly)? start|available to start)\b", re.I), "notice_period",
     "Notice period and earliest start date"),
    (re.compile(r"\b(llm|large language model|generative ai|genai)\b", re.I), "llm_features",
     "Any LLM or generative AI work to point to"),
    (re.compile(r"\b(metrics|scale|millions of|high[- ]traffic|throughput)\b", re.I), "metrics",
     "A quantified result at scale (users, throughput, uptime, cost)"),
]

MET_VALUE = {"yes": 1.0, "partial": 0.5, "no": 0.0, "unknown": 0.5}


def _clean(line: str) -> str:
    return re.sub(r"\s+", " ", BULLET.sub("", line)).strip(" -•*:;")


def extract_requirements(listing: str, limit: int = 15) -> list[dict]:
    """Requirement lines from a listing: bullets under requirement headers, else cue sentences."""
    lines = [ln for ln in (listing or "").splitlines()]
    reqs: list[dict] = []
    section = None
    for raw in lines:
        line = raw.strip()
        if not line:
            continue
        is_bullet = bool(BULLET.match(line))
        if not is_bullet and len(line) < 70 and (HEADER_REQUIRED.search(line) or HEADER_NICE.search(line)):
            section = "nice" if HEADER_NICE.search(line) else "required"
            continue
        if not is_bullet and len(line) < 60 and line.endswith(":"):
            section = None
            continue
        text = _clean(line)
        if len(text) < 8 and not (is_bullet and find_skills(text)):
            continue
        relevant = (is_bullet and section) or REQUIREMENT_CUES.search(text) or (is_bullet and find_skills(text))
        if not relevant:
            continue
        if not is_bullet and len(text) > 220:
            # long prose paragraph: split into sentences and keep requirement-like ones
            for sentence in re.split(r"(?<=[.!?])\s+", text):
                if REQUIREMENT_CUES.search(sentence) and (find_skills(sentence) or YEARS.search(sentence)):
                    reqs.append({"text": _clean(sentence)[:240], "nice": bool(NICE_CUES.search(sentence))})
            continue
        reqs.append({"text": text[:240], "nice": section == "nice" or bool(NICE_CUES.search(text))})
    seen, out = set(), []
    for req in reqs:
        key = req["text"].lower()
        if key not in seen:
            seen.add(key)
            out.append(req)
    return out[:limit]


def assess_requirement(text: str, have: set[str], years: int,
                       languages: list[str] | None = None) -> tuple[str, list[str], list[str]]:
    """Return (met, matched skills, missing skills) for one requirement line."""
    skills = find_skills(text)
    for language in languages or []:
        if not skills and re.search(rf"\b{re.escape(language)}\b", text, re.I):
            return "yes", [], []
    matched = [s for s in skills if s in have]
    missing = [s for s in skills if s not in have]
    year_match = YEARS.search(text)
    if year_match:
        need = int(year_match.group(1))
        if need > 25:  # e.g. "2015" mis-read; ignore
            year_match = None
        elif not skills:
            if years >= need:
                return "yes", matched, missing
            return ("partial" if years >= need - 2 else "no"), matched, missing
    if not skills:
        return "unknown", matched, missing
    alternatives = re.search(r"\b(or|either|one of|such as|e\.g\.|like)\b|/", text, re.I)
    if not missing or (alternatives and matched):
        return "yes", matched, missing
    if matched:
        return "partial", matched, missing
    if alternatives and re.search(r"\b(another|other|similar|equivalent|comparable)\b", text, re.I):
        return "partial", matched, missing
    return "no", matched, missing



def _role_family(profile: dict, title: str) -> tuple[float, str]:
    families = (profile.get("targets") or {}).get("role_families") or []
    best, name = 0.0, ""
    lowered = title.lower()
    for fam in families:
        if any(k in lowered for k in fam.get("keywords", [])):
            if fam.get("weight", 1.0) > best:
                best, name = fam.get("weight", 1.0), fam["name"]
    if not families:
        return 0.7, ""
    return (best or 0.3), name


def _location_fit(profile: dict, text: str) -> tuple[float, str]:
    targets = profile.get("targets") or {}
    lowered = text.lower()
    for bad in targets.get("locations_bad", []):
        if bad in lowered:
            return 0.0, f"location restriction: '{bad}'"
    for ok in targets.get("locations_ok", []):
        if re.search(rf"\b{re.escape(ok)}\b", lowered):
            return 1.0, f"location looks open ('{ok}')"
    return 0.5, "location not stated clearly"


def analyse(profile: dict, role: str, listing: str, location: str = "", company: str = "") -> dict:
    """Score a role. Returns hub fields (fitScore, requirements, gaps, fitNotes, questions) plus a breakdown."""
    have = profile_skills(profile)
    years = years_of_experience(profile)
    raw_reqs = extract_requirements(listing)
    requirements, all_missing, all_matched = [], [], []
    weighted, weights = 0.0, 0.0
    for req in raw_reqs:
        met, matched, missing = assess_requirement(req["text"], have, years, profile.get("languages"))
        requirements.append({"text": req["text"], "met": met})
        weight = 0.5 if req["nice"] else 1.0
        weighted += MET_VALUE[met] * weight
        weights += weight
        all_matched += matched
        if not req["nice"] or met == "no":
            all_missing += [m for m in missing if m not in all_missing]

    listing_skills = find_skills(f"{role}\n{listing}")
    if weights:
        coverage = weighted / weights
    elif listing_skills:
        coverage = sum(1 for s in listing_skills if s in have) / len(listing_skills)
    else:
        coverage = 0.5
    family, family_name = _role_family(profile, role)
    loc_score, loc_note = _location_fit(profile, f"{location}\n{listing}")
    if JUNIOR.search(role):
        seniority = 0.0
    elif SENIOR.search(role):
        seniority = 1.0
    else:
        seniority = 0.6
    score = round(100 * (0.6 * coverage + 0.2 * family + 0.1 * loc_score + 0.1 * seniority))
    if loc_score == 0.0:
        score = min(score, 40)
    exclude = [k for k in (profile.get("targets") or {}).get("exclude_keywords", []) if re.search(rf"\b{k}\b", role, re.I)]
    if exclude:
        score = min(score, 30)

    missing = [m for m in dict.fromkeys(all_missing) if m not in have]
    gaps = []
    for skill in missing:
        nearest = NEAREST.get(skill)
        gaps.append(f"{skill}: not on record. Closest real experience: {nearest}." if nearest else f"{skill}: not on record.")
    matched = list(dict.fromkeys(s for s in listing_skills if s in have))

    facts = profile.get("facts") or {}
    questions = []
    for rx, key, label in QUESTION_PATTERNS:
        if rx.search(listing or "") and not facts.get(key):
            questions.append(label)
    if any(r["met"] == "unknown" for r in requirements):
        questions.append("Confirm the requirements marked unknown")

    notes = []
    if family_name:
        notes.append(f"Role family: {family_name}.")
    if matched:
        notes.append("Matches: " + ", ".join(matched[:10]) + ".")
    if missing:
        notes.append("Gaps: " + ", ".join(missing) + ".")
    notes.append(loc_note[0].upper() + loc_note[1:] + ".")
    if exclude:
        notes.append(f"Title contains excluded keyword(s): {', '.join(exclude)}.")

    return {
        "fitScore": max(0, min(100, score)),
        "requirements": requirements,
        "gaps": " ".join(gaps),
        "fitNotes": " ".join(notes),
        "questions": questions,
        "breakdown": {
            "requirement_coverage": round(coverage, 2),
            "role_family": round(family, 2),
            "location": loc_score,
            "seniority": seniority,
            "matched_skills": matched,
            "missing_skills": missing,
            "weights": "60% requirements, 20% role family, 10% location, 10% seniority",
        },
    }
