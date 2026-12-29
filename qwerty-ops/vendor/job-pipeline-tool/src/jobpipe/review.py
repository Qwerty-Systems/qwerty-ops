"""Reviewer: fact-check any CV, letter or answer against the profile.

Errors block approval (unsupported skills, numbers or employers, placeholders,
inflated years). Warnings are tone and length notes for a human or AI to weigh.
"""

from __future__ import annotations

import re

from .profile import corpus, years_of_experience
from .skills import find_skills, profile_skills

PLACEHOLDER = re.compile(r"\[[^\]]{1,40}\]|\{\{.*?\}\}|\bTBD\b|\bTODO\b|\bXX+\b|lorem ipsum|<insert|\?\?\?", re.I)
GAP_FRAMING = re.compile(
    r"\b(not (yet )?used|haven'?t used|have not (yet )?used|new to|learning|keen to learn|pick (it )?up|"
    r"closest|no production|not on record|willing to learn|ramp up)\b",
    re.I,
)
NUMBER_CLAIM = re.compile(
    r"(?<![\w.])(\d[\d,.]*)\s*(%|percent|k\b|m\b|x\b|\+)?\s*"
    r"(users|customers|clients|schools|learners|students|staff|people|engineers|developers|markets|countries|"
    r"requests|transactions|downloads|subscribers|tenants|members|services|ms|seconds|hours|uptime|"
    r"million|thousand|years?)?",
    re.I,
)
YEARS_CLAIM = re.compile(r"(\d{1,2})\s*\+?\s*years", re.I)
FILLER = ["passionate", "synergy", "rockstar", "ninja", "guru", "results-driven", "go-getter",
          "think outside the box", "hard-working", "team player", "dynamic", "world-class", "cutting-edge"]
EMPLOYER_CUE = re.compile(r"\b(?:at|for|with|joined)\s+((?:[A-Z][\w&.-]+)(?:\s+[A-Z][\w&.-]+){0,3})")

LIMITS = {"cover": 400, "cv": 900, "answer": 350, "script": 480}


def _supported(digits: str, suffix: str | None, unit: str | None, haystack: str) -> bool:
    """True when the haystack states the same number with the same suffix or unit nearby."""
    num = r"[,.]?".join(re.escape(ch) for ch in digits)
    pattern = rf"(?<![\d,.]){num}(?![\d])"
    if suffix:
        pattern += r"\s*" + (r"(?:%|percent)" if suffix.lower() in ("%", "percent") else re.escape(suffix.lower()))
    if unit:
        pattern += rf".{{0,40}}?{re.escape(unit.lower()[:5])}"
    return re.search(pattern, haystack) is not None


def _numbers_ok(line: str, text_corpus: str, allowed: str) -> list[str]:
    bad = []
    for m in NUMBER_CLAIM.finditer(line):
        raw, suffix, unit = m.group(1), m.group(2), m.group(3)
        number = raw.rstrip(".,")
        if not number or not (suffix or unit):
            continue  # bare numbers (dates, phone digits, "team of 5") are checked by a human
        if unit and unit.lower().startswith("year"):
            continue  # handled by the years check
        digits = number.replace(",", "")
        if _supported(digits, suffix, unit, text_corpus) or _supported(digits, suffix, unit, allowed):
            continue
        bad.append(m.group(0).strip())
    return bad


def review(text: str, profile: dict, *, kind: str = "cv", allowed_terms: list[str] | None = None) -> dict:
    """Return {passed, errors, warnings}. `allowed_terms` covers the target company, role and listing."""
    have = profile_skills(profile)
    text_corpus = corpus(profile)
    allowed = " ".join(allowed_terms or []).lower()
    allowed_skills = set(find_skills(" ".join(allowed_terms or [])))
    years = years_of_experience(profile)
    known_orgs = " ".join(
        [j.get("company", "") for j in profile.get("experience") or []]
        + [p.get("name", "") for p in profile.get("projects") or []]
        + [e.get("institution", "") for e in (profile.get("education") or []) + (profile.get("certifications") or [])]
        + [profile.get("name", "")]
    ).lower() + " " + allowed
    errors, warnings = [], []

    for number, line in enumerate((text or "").splitlines(), start=1):
        stripped = line.strip()
        if not stripped:
            continue
        if PLACEHOLDER.search(stripped):
            errors.append({"line": number, "text": stripped, "issue": "placeholder or unfinished text"})
        framing = bool(GAP_FRAMING.search(stripped))
        unsupported = [s for s in find_skills(stripped) if s not in have]
        if unsupported and not framing:
            errors.append({"line": number, "text": stripped,
                           "issue": f"claims skills not in the profile: {', '.join(unsupported)}"})
        elif unsupported and framing:
            # honest gap framing is fine, but only for skills the listing actually asks for
            stray = [s for s in unsupported if s not in allowed_skills]
            if stray:
                warnings.append({"line": number, "text": stripped,
                                 "issue": f"mentions skills the listing does not ask for: {', '.join(stray)}"})
        for claim in _numbers_ok(stripped, text_corpus, allowed):
            errors.append({"line": number, "text": stripped, "issue": f"number not supported by the profile: '{claim}'"})
        for m in YEARS_CLAIM.finditer(stripped):
            if int(m.group(1)) > years and not re.search(r"\b(require|ask|need|looking for)", stripped, re.I):
                errors.append({"line": number, "text": stripped,
                               "issue": f"claims {m.group(1)} years; the profile supports about {years}"})
        for m in EMPLOYER_CUE.finditer(stripped):
            name = m.group(1).strip(".,")
            first = name.split()[0].lower()
            if first in {"the", "a", "an", "my", "our", "your", "this", "i", "me", "you"}:
                continue
            if find_skills(name) or re.search(rf"\b{re.escape(first)}\b", known_orgs):
                continue
            issue = {"line": number, "text": stripped,
                     "issue": f"'{name}' is not an employer, project or target named in the profile or listing"}
            before = stripped[: m.start()] + m.group(0).split()[0]
            if re.search(r"\b(worked|working|employed|interned)\s+(at|for|with)$|\bjoined$", before, re.I):
                errors.append(issue)  # claims employment somewhere the profile never mentions
            elif name.lower() not in text_corpus:
                warnings.append(issue)
        for word in FILLER:
            if re.search(rf"\b{re.escape(word)}\b", stripped, re.I):
                warnings.append({"line": number, "text": stripped, "issue": f"filler word '{word}'"})

    words = len(re.findall(r"\w+", text or ""))
    limit = LIMITS.get(kind)
    if limit and words > limit:
        warnings.append({"line": 0, "text": "", "issue": f"{words} words; aim for at most {limit} for a {kind}"})
    return {"passed": not errors, "errors": errors, "warnings": warnings, "words": words}
