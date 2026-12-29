"""Adapters for boards with public APIs or RSS feeds."""

from __future__ import annotations

import re
import urllib.parse
import xml.etree.ElementTree as ET
from datetime import datetime, timezone
from typing import Callable

from .base import SourceError, get, get_json, html_to_text


def _job(**kw) -> dict:
    kw["listing"] = (kw.get("listing") or "")[:12000]
    return {k: (v.strip() if isinstance(v, str) else v) for k, v in kw.items()}


def _salary(lo, hi, cur="") -> str:
    if lo and hi:
        return f"{cur} {lo}-{hi}".strip()
    return f"{cur} {lo or hi}".strip() if (lo or hi) else ""


def parse_remotive(data: dict) -> list[dict]:
    return [
        _job(role=j.get("title", ""), company=j.get("company_name", ""), link=j.get("url", ""), source="Remotive",
             location=j.get("candidate_required_location", ""), salary=j.get("salary", ""),
             listing=html_to_text(j.get("description", "")), posted=(j.get("publication_date") or "")[:10])
        for j in data.get("jobs", [])
    ]


def remotive(term: str, limit: int) -> list[dict]:
    q = urllib.parse.urlencode({"search": term, "limit": limit})
    return parse_remotive(get_json(f"https://remotive.com/api/remote-jobs?{q}", check_robots=False))[:limit]


def parse_remoteok(data: list) -> list[dict]:
    out = []
    for j in data:
        if not isinstance(j, dict) or "position" not in j:
            continue  # first element is the API's legal notice
        out.append(_job(role=j.get("position", ""), company=j.get("company", ""),
                        link=j.get("url") or j.get("apply_url", ""), source="Remote OK",
                        location=j.get("location", "") or "Remote", salary=_salary(j.get("salary_min"), j.get("salary_max"), "USD"),
                        listing=html_to_text(j.get("description", "")), posted=(j.get("date") or "")[:10],
                        tags=j.get("tags", [])))
    return out


def remoteok(term: str, limit: int) -> list[dict]:
    jobs = parse_remoteok(get_json("https://remoteok.com/api", check_robots=False))
    words = term.lower().split()
    hits = [j for j in jobs if all(w in f"{j['role']} {' '.join(j.get('tags', []))} {j['listing'][:2000]}".lower() for w in words)]
    return hits[:limit]


def parse_wwr(xml_text: str) -> list[dict]:
    out = []
    root = ET.fromstring(xml_text)
    for item in root.iter("item"):
        title = item.findtext("title") or ""
        company, _, role = title.partition(":")
        if not role:
            company, role = "", title
        pub = item.findtext("pubDate") or ""
        try:
            posted = datetime.strptime(pub[:25].strip(), "%a, %d %b %Y %H:%M:%S").date().isoformat()
        except ValueError:
            posted = ""
        out.append(_job(role=role, company=company, link=item.findtext("link") or "", source="We Work Remotely",
                        location=item.findtext("region") or "Remote", salary="",
                        listing=html_to_text(item.findtext("description") or ""), posted=posted))
    return out


WWR_FEEDS = [
    "https://weworkremotely.com/categories/remote-full-stack-programming-jobs.rss",
    "https://weworkremotely.com/categories/remote-back-end-programming-jobs.rss",
    "https://weworkremotely.com/categories/remote-devops-sysadmin-jobs.rss",
]


def weworkremotely(term: str, limit: int) -> list[dict]:
    jobs, errors = [], []
    for feed in WWR_FEEDS:
        try:
            jobs += parse_wwr(get(feed, accept="application/rss+xml"))
        except SourceError as exc:
            errors.append(str(exc))
    if not jobs and errors:
        raise SourceError(errors[0])
    words = term.lower().split()
    return [j for j in jobs if all(w in f"{j['role']} {j['listing'][:3000]}".lower() for w in words)][:limit]


def parse_himalayas(data: dict) -> list[dict]:
    out = []
    for j in data.get("jobs", []):
        pub = j.get("pubDate")
        posted = datetime.fromtimestamp(pub, tz=timezone.utc).date().isoformat() if isinstance(pub, (int, float)) else str(pub or "")[:10]
        out.append(_job(role=j.get("title", ""), company=j.get("companyName", ""),
                        link=j.get("applicationLink") or j.get("guid", ""), source="Himalayas",
                        location=", ".join(j.get("locationRestrictions") or []) or "Remote (worldwide)",
                        salary=_salary(j.get("minSalary"), j.get("maxSalary"), j.get("currency") or ""),
                        listing=html_to_text(j.get("description") or j.get("excerpt") or ""), posted=posted))
    return out


def himalayas(term: str, limit: int) -> list[dict]:
    q = urllib.parse.urlencode({"q": term})
    return parse_himalayas(get_json(f"https://himalayas.app/jobs/api/search?{q}", check_robots=False))[:limit]


def parse_jobicy(data: dict) -> list[dict]:
    return [
        _job(role=j.get("jobTitle", ""), company=j.get("companyName", ""), link=j.get("url", ""), source="Jobicy",
             location=j.get("jobGeo", "") or "Remote",
             salary=_salary(j.get("annualSalaryMin"), j.get("annualSalaryMax"), j.get("salaryCurrency") or ""),
             listing=html_to_text(j.get("jobDescription") or j.get("jobExcerpt") or ""), posted=(j.get("pubDate") or "")[:10])
        for j in data.get("jobs", [])
    ]


def jobicy(term: str, limit: int) -> list[dict]:
    tag = re.sub(r"\s+", "-", term.strip().lower())
    q = urllib.parse.urlencode({"count": min(limit, 50), "tag": tag})
    return parse_jobicy(get_json(f"https://jobicy.com/api/v2/remote-jobs?{q}", check_robots=False))[:limit]


ADAPTERS: dict[str, Callable[[str, int], list[dict]]] = {
    "remotive": remotive,
    "remoteok": remoteok,
    "weworkremotely": weworkremotely,
    "himalayas": himalayas,
    "jobicy": jobicy,
}


def search_all(terms: list[str], sources: list[str] | None = None, per_source: int = 20) -> dict:
    """Search every adapter for every term. Failures are reported per source, never raised."""
    jobs, errors, seen = [], {}, set()
    for name in sources or list(ADAPTERS):
        adapter = ADAPTERS.get(name)
        if adapter is None:
            errors[name] = f"unknown source; choose from {sorted(ADAPTERS)}"
            continue
        for term in terms:
            try:
                for job in adapter(term, per_source):
                    key = job.get("link") or f"{job.get('company')}|{job.get('role')}".lower()
                    if key not in seen:
                        seen.add(key)
                        job["matchedTerm"] = term
                        jobs.append(job)
            except SourceError as exc:
                errors[name] = str(exc)
                break
            except Exception as exc:  # malformed feed etc.
                errors[name] = f"{type(exc).__name__}: {exc}"
                break
    return {"jobs": jobs, "errors": errors, "searched": [s for s in (sources or list(ADAPTERS))]}
