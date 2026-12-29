"""HTTP helpers that respect robots.txt and a hard block-list."""

from __future__ import annotations

import html
import json
import re
import urllib.error
import urllib.parse
import urllib.request
import urllib.robotparser
from functools import lru_cache

USER_AGENT = "jobpipe/0.1 (personal job search assistant)"
TIMEOUT = 20

# Sites whose terms or robots rules forbid automated reading. Ask the person for
# pasted text or screenshots instead; never work around these.
BLOCKED_DOMAINS = {
    "linkedin.com", "indeed.com", "glassdoor.com", "reliefweb.int", "unjobs.org",
    "unjobnet.org", "idealist.org",
}


class SourceError(Exception):
    pass


def _host(url: str) -> str:
    return (urllib.parse.urlparse(url).hostname or "").lower()


def is_blocked(url: str) -> bool:
    host = _host(url)
    return any(host == d or host.endswith("." + d) for d in BLOCKED_DOMAINS)


@lru_cache(maxsize=64)
def _robots(origin: str) -> urllib.robotparser.RobotFileParser | None:
    parser = urllib.robotparser.RobotFileParser()
    try:
        req = urllib.request.Request(origin + "/robots.txt", headers={"User-Agent": USER_AGENT})
        with urllib.request.urlopen(req, timeout=TIMEOUT) as resp:
            parser.parse(resp.read().decode("utf-8", "replace").splitlines())
        return parser
    except Exception:
        return None  # no robots.txt reachable: treat as allowed


def allowed_by_robots(url: str) -> bool:
    parts = urllib.parse.urlparse(url)
    parser = _robots(f"{parts.scheme}://{parts.netloc}")
    return True if parser is None else parser.can_fetch(USER_AGENT, url)


def get(url: str, *, accept: str = "*/*", check_robots: bool = True) -> str:
    if is_blocked(url):
        raise SourceError(f"{_host(url)} does not allow automated reading. Paste the listing text or a screenshot instead.")
    if check_robots and not allowed_by_robots(url):
        raise SourceError(f"robots.txt on {_host(url)} disallows {url}. Paste the listing text instead.")
    req = urllib.request.Request(url, headers={"User-Agent": USER_AGENT, "Accept": accept})
    try:
        with urllib.request.urlopen(req, timeout=TIMEOUT) as resp:
            charset = resp.headers.get_content_charset() or "utf-8"
            return resp.read().decode(charset, "replace")
    except urllib.error.HTTPError as exc:
        raise SourceError(f"{_host(url)} answered HTTP {exc.code}") from exc
    except (urllib.error.URLError, TimeoutError, OSError) as exc:
        raise SourceError(f"could not reach {_host(url)}: {getattr(exc, 'reason', exc)}") from exc


def get_json(url: str, **kw):
    return json.loads(get(url, accept="application/json", **kw))


def html_to_text(raw: str) -> str:
    raw = re.sub(r"(?is)<(script|style|noscript)[^>]*>.*?</\1>", " ", raw or "")
    raw = re.sub(r"(?i)<li[^>]*>", "\n- ", raw)
    raw = re.sub(r"(?i)<br\s*/?>|</p>|</div>|</h\d>|</li>|<h\d[^>]*>", "\n", raw)
    text = html.unescape(re.sub(r"<[^>]+>", " ", raw))
    lines = [re.sub(r"[ \t ]+", " ", ln).strip() for ln in text.splitlines()]
    out, blank = [], False
    for ln in lines:
        if ln:
            out.append(ln)
            blank = False
        elif not blank:
            out.append("")
            blank = True
    return "\n".join(out).strip()


def fetch_listing(url: str) -> dict:
    """Read one job page (when allowed) and return {url, title, text}."""
    page = get(url)
    title = re.search(r"(?is)<title[^>]*>(.*?)</title>", page)
    main = re.search(r"(?is)<main[^>]*>(.*?)</main>", page) or re.search(r"(?is)<body[^>]*>(.*?)</body>", page)
    return {
        "url": url,
        "title": html.unescape(title.group(1)).strip() if title else "",
        "text": html_to_text(main.group(1) if main else page)[:20000],
    }
